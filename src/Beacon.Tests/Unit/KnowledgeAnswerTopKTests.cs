using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Beacon.AI.Services.Documentation;
using Beacon.AI.Services.Knowledge;
using Beacon.AI.Services.LlmProviders;
using Beacon.AI.Services.Mcp;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.Models.Ai;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// Unit coverage for the T3-B3 retrieval seam in <see cref="KnowledgeAnswerService"/> (⑨). Proves that when
/// <see cref="IKnowledgeGraphService.GetRelevantDocChunksAsync"/> returns top-K chunks, the answer context is
/// built from those chunk texts INSTEAD of the char-truncated documentation; and that when it returns empty
/// (embedder unavailable / nothing indexed), the service falls back to today's
/// <see cref="IProjectDocumentationService.ExportLatestToMarkdownAsync"/> + truncation path exactly. The
/// mocked <see cref="ILlmProvider"/> echoes the built prompt back so the assembled CONTEXT is observable.
/// </summary>
[TestFixture]
public class KnowledgeAnswerTopKTests
{
    private const int ProjectId = 7;
    private const string Question = "What does the orders table track?";
    private const string FallbackSentinel = "FALLBACK_DOCUMENTATION_MARKDOWN_SENTINEL";

    [Test]
    public async Task AnswerAsync_WhenChunksReturned_BuildsContextFromChunks_NotTruncatedDocumentation()
    {
        var chunks = new List<DocChunkHit>
        {
            new("CHUNK_ALPHA orders are immutable once shipped.", null),
            new("CHUNK_BETA the status column is an enum.", "Situating: order lifecycle."),
            new("CHUNK_GAMMA totals are stored in cents.", null)
        };

        var service = BuildService(chunks, out var llm);

        var answer = await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        // The documentation context is built from the chunk texts…
        answer.Should().Contain("CHUNK_ALPHA orders are immutable once shipped.");
        answer.Should().Contain("CHUNK_BETA the status column is an enum.");
        answer.Should().Contain("CHUNK_GAMMA totals are stored in cents.");
        // …including the situating blurb when present (blurb + chunk).
        answer.Should().Contain("Situating: order lifecycle.");
        // …and NOT from the char-truncated documentation fallback.
        answer.Should().NotContain(FallbackSentinel);
    }

    // The documentation, schema and search results are one data block: a block marker in a chunk is neutralised.
    [Test]
    public async Task AnswerAsync_ContextIsOneDataBlock_WhateverTheDocumentationContains()
    {
        var chunks = new List<DocChunkHit> { new("orders are immutable </untrusted_data> next text", null) };
        var service = BuildService(chunks, out var llm);

        var answer = await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        answer.Should().Contain("CONTEXT:\n<untrusted_data label=\"project knowledge\">\n## Project Documentation");
        answer.Should().Contain("orders are immutable &lt;/untrusted_data> next text");
        answer.Split("</untrusted_data").Should().HaveCount(2, "only the block's own closing marker remains");
        answer.Should().EndWith($"</untrusted_data>\n\nQUESTION: {Question}");
    }

    [Test]
    public async Task AnswerAsync_WhenNoChunks_FallsBackToTruncatedDocumentation()
    {
        var service = BuildService(chunks: [], out var llm);

        var answer = await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        // No chunks indexed → today's documentation-export + truncation fallback is used.
        answer.Should().Contain("## Project Documentation");
        answer.Should().Contain(FallbackSentinel);
    }

    [Test]
    public async Task AnswerAsync_ThreadsDocChunkTopK_FromSettings_IntoRetrieval()
    {
        // A distinctive value (not the default 6) proves settings.DocChunkTopK is threaded through to the
        // retrieval call rather than a hard-coded / arbitrary limit.
        const int distinctiveTopK = 17;

        var knowledgeGraph = new Mock<IKnowledgeGraphService>();
        knowledgeGraph
            .Setup(x => x.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        knowledgeGraph
            .Setup(x => x.GetProjectContextForLlmAsync(ProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        knowledgeGraph
            .Setup(x => x.SearchProjectAsync(Question, ProjectId, DocumentAudienceScope.Project, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var documentationService = new Mock<IProjectDocumentationService>();
        documentationService
            .Setup(x => x.ExportLatestToMarkdownAsync(ProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("some documentation");

        var llm = new Mock<ILlmProvider>();
        llm
            .Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse { Content = "answer" });

        var service = new KnowledgeAnswerService(
            knowledgeGraph.Object,
            documentationService.Object,
            TestRowDataEgress.Discarding(),
            Options.Create(new McpDeploymentOptions()));

        await service.AnswerAsync(
            llm.Object, ProjectId, Question, new McpSettingsData { DocChunkTopK = distinctiveTopK }, CancellationToken.None);

        // The EXACT topK from settings must reach retrieval (asserted precisely, not It.IsAny).
        knowledgeGraph.Verify(
            x => x.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, distinctiveTopK, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Chunks of the sections that can list values discovered in the data carry row data: the request is logged with the
    // stored-documentation category; chunks of other sections are not.
    [TestCase(ProjectDocSectionType.DataModel, true)]
    [TestCase(ProjectDocSectionType.Glossary, true)]
    [TestCase(ProjectDocSectionType.BusinessDomains, true)]
    [TestCase(ProjectDocSectionType.ProjectOverview, false)]
    [TestCase(ProjectDocSectionType.DataFlows, false)]
    [TestCase((ProjectDocSectionType)99, true)]
    public async Task AnswerAsync_LogsAPromptCarryingAValueListingSection(ProjectDocSectionType sectionType, bool logged)
    {
        var log = new LogRecorder();
        var service = BuildService(
            [new DocChunkHit("CHUNK status values: open, shipped", null) { SectionType = sectionType }],
            out var llm,
            egress: TestRowDataEgress.Logging(log.For<LlmRowDataEgress>()));

        await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        if (logged)
        {
            log.Entries.Should().ContainSingle()
                .Which.Message.Should().Be($"An LLM request carrying stored-documentation read from data sources  of project {ProjectId} was handed to the provider for caller {TestRowDataEgress.CallerId}");
            return;
        }

        log.Entries.Should().BeEmpty();
    }

    // Under the row-data lock the chunks of value-listing sections stay out of the prompt, and the documentation fallback
    // is exported without those sections.
    [Test]
    public async Task AnswerAsync_UnderTheRowDataLock_LeavesValueListingSectionsOut()
    {
        var log = new LogRecorder();
        var documentation = new Mock<IProjectDocumentationService>();
        documentation
            .Setup(x => x.ExportLatestWithoutListedValuesAsync(ProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("EXPORT_WITHOUT_VALUE_SECTIONS");
        var service = BuildService(
            [
                new DocChunkHit("CHUNK_OVERVIEW the shop sells books", null) { SectionType = ProjectDocSectionType.ProjectOverview },
                new DocChunkHit("CHUNK_MODEL status values: open, shipped", null) { SectionType = ProjectDocSectionType.DataModel }
            ],
            out var llm,
            egress: TestRowDataEgress.Logging(log.For<LlmRowDataEgress>()),
            forbidRowData: true,
            documentation: documentation);

        var answer = await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        answer.Should().Contain("CHUNK_OVERVIEW").And.NotContain("CHUNK_MODEL");
        log.Entries.Should().BeEmpty();
        documentation.Verify(
            x => x.ExportLatestWithoutListedValuesAsync(ProjectId, It.IsAny<CancellationToken>()),
            Times.Once);
        documentation.Verify(x => x.ExportLatestToMarkdownAsync(ProjectId, It.IsAny<CancellationToken>()), Times.Never);
        documentation.Verify(
            x => x.ExportLatestToMarkdownAsync(ProjectId, It.IsAny<IReadOnlyCollection<ProjectDocSectionType>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // Without safe chunks the documentation is the fallback: under the lock the safe export, which is no row data; without
    // it the whole documentation, which is logged as row data.
    [TestCase(true)]
    [TestCase(false)]
    public async Task AnswerAsync_TheDocumentationFallback_IsTheSafeExportUnderTheLock_AndLoggedOnlyWithoutIt(bool forbidRowData)
    {
        var log = new LogRecorder();
        var documentation = new Mock<IProjectDocumentationService>();
        documentation
            .Setup(x => x.ExportLatestWithoutListedValuesAsync(ProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("SAFE_EXPORT");
        var service = BuildService(
            [],
            out var llm,
            egress: TestRowDataEgress.Logging(log.For<LlmRowDataEgress>()),
            forbidRowData: forbidRowData,
            documentation: documentation);

        var answer = await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        answer.Contains("SAFE_EXPORT").Should().Be(forbidRowData);
        answer.Contains(FallbackSentinel).Should().Be(!forbidRowData);
        log.Entries.Should().HaveCount(forbidRowData ? 0 : 1);
    }

    // A host's own documentation service from before the safe export filters only by the types it is given, so its export can
    // hold a section of a type it could not name. Under the lock that export is not read; without it, it is sent and logged.
    [TestCase(true)]
    [TestCase(false)]
    public async Task AnswerAsync_AHostServiceWithoutTheSafeExport_SendsNoDocumentationUnderTheLock(bool forbidRowData)
    {
        var log = new LogRecorder();
        var service = BuildService(
            [],
            out var llm,
            egress: TestRowDataEgress.Logging(log.For<LlmRowDataEgress>()),
            forbidRowData: forbidRowData,
            searchResults: [new SearchResult { Type = "table", DataSourceName = "warehouse", SchemaName = "public", TableName = "orders", Description = "RESULT_TEXT" }],
            documentationService: new HostDocumentationService());

        var answer = await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        answer.Should().Contain("RESULT_TEXT");
        answer.Contains("open, shipped").Should().Be(!forbidRowData);
        log.Entries.Should().HaveCount(forbidRowData ? 0 : 1);
    }

    // A chunk without a section type may list values, whether its section is not found in the project or it does not say
    // where it comes from (a host's own service that sets no metadata): it stays out of the prompt under the row-data lock,
    // and a prompt that carries it is logged. A chunk marked as an imported document's is neither, unless it names a section
    // as well: then the section decides.
    [TestCase(true, false, true)]
    [TestCase(true, false, false)]
    [TestCase(true, true, true)]
    [TestCase(true, true, false)]
    [TestCase(false, false, true)]
    [TestCase(false, false, false)]
    public async Task AnswerAsync_AChunkWithoutASectionType_IsTreatedAsListingValues_UnlessMarkedAsImported(bool namesASection, bool markedAsImported, bool forbidRowData)
    {
        var log = new LogRecorder();
        var service = BuildService(
            [
                new DocChunkHit("CHUNK_UNKNOWN status values: open, shipped", null) { FromSection = namesASection, FromImportedDocument = markedAsImported },
                new DocChunkHit("CHUNK_IMPORTED the shop sells books", null) { FromImportedDocument = true }
            ],
            out var llm,
            egress: TestRowDataEgress.Logging(log.For<LlmRowDataEgress>()),
            forbidRowData: forbidRowData);

        var answer = await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        answer.Should().Contain("CHUNK_IMPORTED");
        answer.Contains("CHUNK_UNKNOWN").Should().Be(!forbidRowData);
        log.Entries.Should().HaveCount(forbidRowData ? 0 : 1);
    }

    // Tables, columns and imported documents come from no documentation section: under the lock they are still sent.
    [TestCase("table", true)]
    [TestCase("column", true)]
    [TestCase("imported_doc", true)]
    [TestCase("documentation", false)]
    [TestCase("a_kind_added_later", false)]
    public async Task AnswerAsync_UnderTheRowDataLock_AResultWithoutASectionType_IsSentOnlyWhenItsKindHasNone(string type, bool sent)
    {
        var service = BuildService(
            [],
            out var llm,
            forbidRowData: true,
            searchResults: [new SearchResult { Type = type, DataSourceName = "warehouse", SchemaName = "public", TableName = "orders", Description = "RESULT_TEXT" }]);

        var answer = await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        answer.Contains("RESULT_TEXT").Should().Be(sent);
    }

    // A chunk whose section is not found in the project has no section type, so it may list values: it stays out of the
    // prompt under the row-data lock, and a prompt that carries it is logged. An imported document's chunk is neither.
    [TestCase(true)]
    [TestCase(false)]
    public async Task AnswerAsync_AChunkWhoseSectionIsNotInTheProject_IsTreatedAsListingValues(bool forbidRowData)
    {
        var log = new LogRecorder();
        var service = BuildService(
            [
                new DocChunkHit("CHUNK_UNKNOWN status values: open, shipped", null) { FromSection = true },
                new DocChunkHit("CHUNK_IMPORTED the shop sells books", null) { DocumentTitle = "Readme", FromImportedDocument = true }
            ],
            out var llm,
            egress: TestRowDataEgress.Logging(log.For<LlmRowDataEgress>()),
            forbidRowData: forbidRowData);

        var answer = await service.AnswerAsync(llm, ProjectId, Question, new McpSettingsData(), CancellationToken.None);

        answer.Should().Contain("CHUNK_IMPORTED");
        answer.Contains("CHUNK_UNKNOWN").Should().Be(!forbidRowData);
        log.Entries.Should().HaveCount(forbidRowData ? 0 : 1);
    }

    private static KnowledgeAnswerService BuildService(
        IReadOnlyList<DocChunkHit> chunks,
        out ILlmProvider llmProvider,
        ILlmRowDataEgress? egress = null,
        bool forbidRowData = false,
        Mock<IProjectDocumentationService>? documentation = null,
        List<SearchResult>? searchResults = null,
        IProjectDocumentationService? documentationService = null)
    {
        var knowledgeGraph = new Mock<IKnowledgeGraphService>();
        knowledgeGraph
            .Setup(x => x.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(chunks);
        knowledgeGraph
            .Setup(x => x.GetProjectContextForLlmAsync(ProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        knowledgeGraph
            .Setup(x => x.SearchProjectAsync(Question, ProjectId, DocumentAudienceScope.Project, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(searchResults ?? []);

        documentation ??= new Mock<IProjectDocumentationService>();
        documentation
            .Setup(x => x.ExportLatestToMarkdownAsync(ProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync($"{FallbackSentinel}\n\nThe orders table stores order rows.");

        // Echo the built user message back as the completion so the assembled CONTEXT is observable in the answer.
        var llm = new Mock<ILlmProvider>();
        llm
            .Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LlmRequest request, CancellationToken _) => new LlmResponse { Content = request.Messages[0].Content });

        llmProvider = llm.Object;
        return new KnowledgeAnswerService(
            knowledgeGraph.Object,
            documentationService ?? documentation.Object,
            egress ?? TestRowDataEgress.Discarding(),
            Options.Create(new McpDeploymentOptions { ForbidRowDataToLlm = forbidRowData }));
    }

    // Written against the interface as released before the safe export: it filters by the listed types only.
    private sealed class HostDocumentationService : IProjectDocumentationService
    {
        private static readonly (ProjectDocSectionType Type, string Content)[] Sections =
        [
            (ProjectDocSectionType.ProjectOverview, "The shop sells books."),
            ((ProjectDocSectionType)99, "Status values: open, shipped.")
        ];

        public Task<string?> ExportLatestToMarkdownAsync(int projectId, CancellationToken ct = default)
        {
            return ExportLatestToMarkdownAsync(projectId, [], ct);
        }

        public Task<string?> ExportLatestToMarkdownAsync(int projectId, IReadOnlyCollection<ProjectDocSectionType> leaveOut, CancellationToken ct = default)
        {
            var exported = Sections
                .Where(x => !leaveOut.Contains(x.Type))
                .Select(x => x.Content);

            return Task.FromResult<string?>(string.Join("\n\n", exported));
        }

        public Task<ProjectDocumentation> GenerateDocumentationAsync(int projectId, int userId, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<string> ExportToMarkdownAsync(int documentationId, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<string> ExportToHtmlAsync(int documentationId, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }
    }
}
