using Beacon.AI.Services.Documentation;
using Beacon.AI.Services.Embeddings;
using Beacon.AI.Services.Knowledge;
using Beacon.AI.Services.LlmProviders;
using Beacon.AI.Services.Mcp;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.Models.Ai;
using Beacon.Core.Services.Metadata;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.RowData;

/// <summary>
/// A knowledge answer carries the project's search results, whose snippets are the stored text of documentation sections.
/// A section that can list values discovered in the data (a data model here) may hold a row value written before the
/// row-data lock: under the lock its search results — from the keyword arm and from the semantic arm — stay out of the
/// prompt, and without the lock they go in and the request is logged with the stored-documentation category. A section
/// whose type cannot be told, or is one the code does not know, counts as such a section. The real project search runs
/// over in-memory rows (§4.7: no database).
/// </summary>
[TestFixture]
public class KnowledgeAnswerSearchResultTests
{
    private const int ProjectId = 41;
    private const int OverviewSectionId = 1;
    private const int ModelSectionId = 2;
    private const int UnknownSectionId = 3;
    private const string RowValue = "alice.horvat@bank.example";

    // In the text of both sections, so the keyword arm finds them.
    private const string KeywordQuestion = "ledger";

    // In no stored text, so only the semantic arm finds the chunks (their vectors are this question's).
    private const string SemanticQuestion = "quarterly close";

    [TestCase(false)]
    [TestCase(true)]
    public async Task UnderTheRowDataLock_AValueListingSectionsSearchResult_StaysOutOfThePrompt(bool semantic)
    {
        var log = new LogRecorder();
        var (service, llm) = Build(semantic, forbidRowData: true, log);

        var answer = await service.AnswerAsync(llm, ProjectId, Question(semantic), new McpSettingsData(), CancellationToken.None);

        answer.Should().Contain("## Relevant Search Results").And.Contain("ledger overview");
        answer.Should().NotContain(RowValue);
        log.Entries.Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task WithoutTheLock_AValueListingSectionsSearchResult_IsSentAndLogged(bool semantic)
    {
        var log = new LogRecorder();
        var (service, llm) = Build(semantic, forbidRowData: false, log);

        var answer = await service.AnswerAsync(llm, ProjectId, Question(semantic), new McpSettingsData(), CancellationToken.None);

        answer.Should().Contain("ledger overview").And.Contain(RowValue);
        log.Entries.Should().ContainSingle()
            .Which.Message.Should().Be($"An LLM request carrying stored-documentation read from data sources  of project {ProjectId} was handed to the provider for caller {TestRowDataEgress.CallerId}");
    }

    // A semantic result whose section is not found (gone, or another project's) has no section type: it may list values.
    [TestCase(false, true)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(true, false)]
    public async Task AResultWhoseSectionIsNotFoundInTheProject_IsTreatedAsListingValues(bool sectionOfAnotherProject, bool forbidRowData)
    {
        var log = new LogRecorder();
        var otherProject = new ProjectDocumentation { ProjectId = ProjectId + 1, Project = new Project { Id = ProjectId + 1, Name = "Other" } };
        var world = World(
            OverviewSection(),
            sectionOfAnotherProject ? Section(UnknownSectionId, ProjectDocSectionType.ProjectOverview, "Another project's overview.", otherProject) : null);
        var (service, llm) = Build(semantic: true, forbidRowData, log, world);

        var answer = await service.AnswerAsync(llm, ProjectId, SemanticQuestion, new McpSettingsData(), CancellationToken.None);

        AssertTreatedAsListingValues(answer, log, forbidRowData);
    }

    // The same for a documentation chunk the answer is built from: another project's section never gives it a type.
    [TestCase(true)]
    [TestCase(false)]
    public async Task AChunkWhoseSectionIsAnotherProjects_IsTreatedAsListingValues(bool forbidRowData)
    {
        var log = new LogRecorder();
        var otherProject = new ProjectDocumentation { ProjectId = ProjectId + 1, Project = new Project { Id = ProjectId + 1, Name = "Other" } };
        var world = World(OverviewSection(), Section(UnknownSectionId, ProjectDocSectionType.ProjectOverview, "Another project's overview.", otherProject));
        var (service, llm) = Build(semantic: true, forbidRowData, log, world, fromChunks: true);

        var answer = await service.AnswerAsync(llm, ProjectId, SemanticQuestion, new McpSettingsData(), CancellationToken.None);

        answer.Should().Contain("## Project Documentation").And.NotContain("## Relevant Search Results");
        AssertTreatedAsListingValues(answer, log, forbidRowData);
    }

    // A stored chunk that names a section and an imported document is no valid chunk: no read returns it, with or without the
    // lock, so its text is neither sent nor logged. The keyword question is in its text and in no other of its document.
    [Test]
    public async Task AChunkNamingASectionAndAnImportedDocument_IsNeverSent(
        [Values("keyword search", "semantic search", "chunks")] string read,
        [Values] bool forbidRowData)
    {
        var log = new LogRecorder();
        var world = World(OverviewSection(), second: null, secondAlsoImported: true);
        var (service, llm) = Build(semantic: read != "keyword search", forbidRowData, log, world, fromChunks: read == "chunks");
        var question = read == "keyword search" ? "ledger customer_email" : SemanticQuestion;

        var answer = await service.AnswerAsync(llm, ProjectId, question, new McpSettingsData(), CancellationToken.None);

        answer.Should().Contain("ledger overview").And.NotContain(RowValue);
        log.Entries.Should().BeEmpty();
    }

    // A stored section type this version does not know (a newer version wrote it) may list values.
    [TestCase(false, true)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(true, false)]
    public async Task AResultOfASectionTypeTheCodeDoesNotKnow_IsTreatedAsListingValues(bool semantic, bool forbidRowData)
    {
        var log = new LogRecorder();
        var world = World(OverviewSection(), Section(UnknownSectionId, (ProjectDocSectionType)99, $"The ledger lists {RowValue}.", Documentation()));
        var (service, llm) = Build(semantic, forbidRowData, log, world);

        var answer = await service.AnswerAsync(llm, ProjectId, Question(semantic), new McpSettingsData(), CancellationToken.None);

        AssertTreatedAsListingValues(answer, log, forbidRowData);
    }

    // Both arms name the section each documentation result comes from; nothing else carries a section.
    [TestCase(false)]
    [TestCase(true)]
    public async Task ProjectSearch_NamesTheSectionOfEachDocumentationResult(bool semantic)
    {
        var results = await KnowledgeGraph(semantic).SearchProjectAsync(Question(semantic), ProjectId, DocumentAudienceScope.Project);

        results.Should().OnlyContain(x => x.Type == "documentation");
        results.Select(x => (x.DocIdentity, x.SectionType)).Should().BeEquivalentTo(
        [
            ($"docsection:{OverviewSectionId}", (ProjectDocSectionType?)ProjectDocSectionType.ProjectOverview),
            ($"docsection:{ModelSectionId}", (ProjectDocSectionType?)ProjectDocSectionType.DataModel)
        ]);
    }

    // The sections of a project search's semantic documentation hits, and of retrieved chunks, read inside the caller's project.
    [TestCase(false)]
    [TestCase(true)]
    public void DocChunkSections_AreReadInsideTheProject_Translates(bool sqlServer)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = KnowledgeGraphService.BuildDocChunkSectionsQuery(context, ProjectId, [1, 2]).ToQueryString();

        sql.Should().Contain(sqlServer ? "[ProjectId] = @" : "project_id = @");
    }

    private static void AssertTreatedAsListingValues(string answer, LogRecorder log, bool forbidRowData)
    {
        answer.Should().Contain("ledger overview", "a section known to list no values is still sent");
        answer.Contains(RowValue).Should().Be(!forbidRowData);
        log.Entries.Should().HaveCount(forbidRowData ? 0 : 1, "a prompt that may carry values is logged");
    }

    private static string Question(bool semantic)
    {
        return semantic ? SemanticQuestion : KeywordQuestion;
    }

    // The answer service over the real project search, or with fromChunks over the real chunk retrieval; no documentation
    // export or schema context, so the results of that one read are all the prompt carries. The provider echoes the prompt.
    private static (KnowledgeAnswerService Service, ILlmProvider Llm) Build(bool semantic, bool forbidRowData, LogRecorder log, IDbContextFactory<BeaconContext>? world = null, bool fromChunks = false)
    {
        var search = KnowledgeGraph(semantic, world);
        var knowledgeGraph = new Mock<IKnowledgeGraphService>();
        knowledgeGraph
            .Setup(x => x.SearchProjectAsync(It.IsAny<string>(), ProjectId, DocumentAudienceScope.Project, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((string query, int projectId, DocumentAudienceScope audience, int maxResults, CancellationToken ct) =>
                fromChunks ? Task.FromResult(new List<SearchResult>()) : search.SearchProjectAsync(query, projectId, audience, maxResults, ct));
        knowledgeGraph
            .Setup(x => x.GetRelevantDocChunksAsync(ProjectId, It.IsAny<string>(), DocumentAudienceScope.Project, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int projectId, string question, DocumentAudienceScope audience, int topK, CancellationToken ct) =>
                fromChunks ? search.GetRelevantDocChunksAsync(projectId, question, audience, topK, ct) : Task.FromResult<IReadOnlyList<DocChunkHit>>([]));
        knowledgeGraph
            .Setup(x => x.GetRelevantDocChunksWithoutListedValuesAsync(ProjectId, It.IsAny<string>(), DocumentAudienceScope.Project, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int projectId, string question, DocumentAudienceScope audience, int topK, CancellationToken ct) =>
                fromChunks
                    ? ((IKnowledgeGraphService)search).GetRelevantDocChunksWithoutListedValuesAsync(projectId, question, audience, topK, ct)
                    : Task.FromResult<IReadOnlyList<DocChunkHit>>([]));
        knowledgeGraph
            .Setup(x => x.GetProjectContextForLlmAsync(ProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);

        var documentation = new Mock<IProjectDocumentationService>();
        documentation
            .Setup(x => x.ExportLatestToMarkdownAsync(ProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        documentation
            .Setup(x => x.ExportLatestWithoutListedValuesAsync(ProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);

        var llm = new Mock<ILlmProvider>();
        llm
            .Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LlmRequest request, CancellationToken _) => new LlmResponse { Content = request.Messages[0].Content });

        var service = new KnowledgeAnswerService(
            knowledgeGraph.Object,
            documentation.Object,
            TestRowDataEgress.Logging(log.For<LlmRowDataEgress>()),
            Options.Create(new McpDeploymentOptions { ForbidRowDataToLlm = forbidRowData }));

        return (service, llm.Object);
    }

    private static KnowledgeGraphService KnowledgeGraph(bool semantic, IDbContextFactory<BeaconContext>? world = null)
    {
        var settings = SettingsProviderMock.Create(new McpSettingsData { EnableSemanticRetrieval = true });

        return new KnowledgeGraphService(
            world ?? World(OverviewSection(), Section(ModelSectionId, ProjectDocSectionType.DataModel, $"The ledger's customer_email lists {RowValue} and more.", Documentation())),
            settings.Object,
            SettingsProviderMock.Unshared(settings.Object),
            semantic ? new FakeEmbeddingService() : Mock.Of<IBeaconEmbeddingService>(),
            Mock.Of<ISchemaGraphService>(),
            Mock.Of<IValueGroundingService>(),
            TestConfiguredDatabases.None,
            new QueryGuardrailService(),
            NullLogger<KnowledgeGraphService>.Instance);
    }

    private static ProjectDocumentation Documentation()
    {
        return new ProjectDocumentation { ProjectId = ProjectId, Project = new Project { Id = ProjectId, Name = "Finance" } };
    }

    private static ProjectDocumentationSection OverviewSection()
    {
        return Section(OverviewSectionId, ProjectDocSectionType.ProjectOverview, "The ledger overview: the shop books its sales.", Documentation());
    }

    // A project with an overview section and a second one written before the lock (null: it is gone), one chunk of each in
    // the project, and the chunks' vectors. With secondAlsoImported the second chunk names an imported document as well.
    private static IDbContextFactory<BeaconContext> World(ProjectDocumentationSection overview, ProjectDocumentationSection? second, bool secondAlsoImported = false)
    {
        var project = new Project { Id = ProjectId, Name = "Finance" };
        var imported = secondAlsoImported
            ? new ProjectImportedDocument { Id = 5, ProjectId = ProjectId, Project = project, SourceKey = "docs", Path = "guide.md", Title = "Guide", Content = "", ContentHash = "hash" }
            : null;
        List<ProjectImportedDocument> documents = imported == null ? [] : [imported];
        var sections = new List<ProjectDocumentationSection> { overview };
        if (second != null)
        {
            sections.Add(second);
        }

        var vector = new FakeEmbeddingService().EmbedAsync(SemanticQuestion, CancellationToken.None).GetAwaiter().GetResult();

        var saved = new List<object>();
        var sets = new Dictionary<Type, object>
        {
            [typeof(Project)] = RecordingBeaconContext.MemorySet([project], saved),
            [typeof(ProjectDataSource)] = RecordingBeaconContext.MemorySet(new List<ProjectDataSource>(), saved),
            [typeof(ProjectDocumentationSection)] = RecordingBeaconContext.MemorySet(sections, saved),
            [typeof(ProjectImportedDocument)] = RecordingBeaconContext.MemorySet(documents, saved),
            [typeof(McpDocChunk)] = RecordingBeaconContext.MemorySet(
                [
                    new McpDocChunk { Id = 10, ProjectId = ProjectId, SourceSectionId = OverviewSectionId, ChunkText = "ledger overview: the shop books its sales" },
                    new McpDocChunk { Id = 11, ProjectId = ProjectId, SourceSectionId = second?.Id ?? UnknownSectionId, ImportedDocumentId = imported?.Id, ImportedDocument = imported, ChunkText = $"customer_email lists {RowValue}" }
                ],
                saved),
            [typeof(McpEmbedding)] = RecordingBeaconContext.MemorySet(
                [
                    Embedding(100, 10, vector),
                    Embedding(101, 11, vector)
                ],
                saved)
        };
        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new InMemoryVectorContext(sets));

        return factory.Object;
    }

    private static ProjectDocumentationSection Section(int id, ProjectDocSectionType type, string content, ProjectDocumentation documentation)
    {
        return new ProjectDocumentationSection
        {
            Id = id,
            SectionType = type,
            Title = type.ToString(),
            Content = content,
            Documentation = documentation
        };
    }

    private static McpEmbedding Embedding(int id, int chunkId, float[] vector)
    {
        return new McpEmbedding
        {
            Id = id,
            ProjectId = ProjectId,
            OwnerType = McpEmbeddingOwnerType.DocChunk,
            OwnerId = chunkId,
            EmbeddingBytes = EmbeddingCodec.ToBytes(vector),
            Model = "bge-small-en-v1.5",
            Dimensions = 384,
            EmbeddingVersion = 1
        };
    }

    /// <summary>Serves the sets from memory and reports a provider other than Npgsql, so retrieval ranks vectors in memory.</summary>
    private sealed class InMemoryVectorContext(IReadOnlyDictionary<Type, object> sets) : BeaconContext(Options, "beacon")
    {
        private static readonly DbContextOptions<InMemoryVectorContext> Options =
            new DbContextOptionsBuilder<InMemoryVectorContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .Options;

        private DatabaseFacade? _database;

        public override DatabaseFacade Database => _database ??= new OtherProviderFacade(this);

        public override DbSet<TEntity> Set<TEntity>() where TEntity : class =>
            sets.TryGetValue(typeof(TEntity), out var set) ? (DbSet<TEntity>)set : base.Set<TEntity>();
    }

    private sealed class OtherProviderFacade(DbContext context) : DatabaseFacade(context)
    {
        public override string? ProviderName => "Microsoft.EntityFrameworkCore.SqlServer";
    }
}
