using System.Reflection;
using System.Text.RegularExpressions;
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.Handlers.Projects;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Core.Services.Metadata;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostDocs;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// The audience a retrieval call serves (§1.12, §1.18): which document audiences each scope returns, that every query over
/// imported documents and chunks carries them in its SQL on both providers, that the three pgvector statements filter on
/// them before their ORDER BY and LIMIT with every value bound, and that a call narrower than the project reads nothing
/// but imported documents.
/// </summary>
[TestFixture]
public class DocumentAudienceTests
{
    private const int ProjectId = 5;
    private const int DataSourceId = 9;

    [Test]
    public void EachScope_ServesItsOwnAudienceAndTheWiderOnes()
    {
        DocumentAudienceScope.Project.Served.Should().BeEquivalentTo([DocumentAudience.Project, DocumentAudience.SignedIn, DocumentAudience.Public]);
        DocumentAudienceScope.SignedIn.Served.Should().BeEquivalentTo([DocumentAudience.SignedIn, DocumentAudience.Public]);
        DocumentAudienceScope.Public.Served.Should().BeEquivalentTo([DocumentAudience.Public]);
        DocumentAudienceScope.Project.DocumentsOnly.Should().BeFalse();
        DocumentAudienceScope.SignedIn.DocumentsOnly.Should().BeTrue();
        DocumentAudienceScope.Public.DocumentsOnly.Should().BeTrue();
    }

    [Test]
    public void TheScopeOfAnAudience_IsItsOwn_AndAnUndefinedValueGetsTheNarrowest()
    {
        DocumentAudienceScope.Of(DocumentAudience.Project).Should().BeSameAs(DocumentAudienceScope.Project);
        DocumentAudienceScope.Of(DocumentAudience.SignedIn).Should().BeSameAs(DocumentAudienceScope.SignedIn);
        DocumentAudienceScope.Of(DocumentAudience.Public).Should().BeSameAs(DocumentAudienceScope.Public);
        DocumentAudienceScope.Of((DocumentAudience)99).Should().BeSameAs(DocumentAudienceScope.Public);
        DocumentAudienceScope.Of((DocumentAudience)(-1)).Should().BeSameAs(DocumentAudienceScope.Public);
    }

    [Test]
    public void AReadWithoutAScope_IsRefused()
    {
        using var context = NpgsqlTestContext.Create();

        var documents = () => context.ProjectImportedDocuments.WhereServed(null!);
        var chunks = () => context.McpDocChunks.WhereServed(null!);

        documents.Should().Throw<ArgumentNullException>();
        chunks.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void EveryQuery_FiltersOnTheServedAudiences_OfTheSourceAndOfAHostDocument_Translates(
        [Values] bool sqlServer,
        [Values] DocumentAudience audience)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        var scope = DocumentAudienceScope.Of(audience);
        var hostAudience = sqlServer ? @"\[HostAudience\] (?:IN \(|= )@" : @"host_audience = ANY \(@";
        var sourceAudience = sqlServer ? @"\.\[Audience\] (?:IN \(|= )@" : @"\.audience = ANY \(@";

        foreach (var (name, sql) in Queries(context, scope))
        {
            Regex.IsMatch(sql, hostAudience, RegexOptions.None, TimeSpan.FromSeconds(1)).Should().BeTrue($"the {name} query filters host documents by audience: {sql}");
            Regex.IsMatch(sql, sourceAudience, RegexOptions.None, TimeSpan.FromSeconds(1)).Should().BeTrue($"the {name} query filters sources by audience: {sql}");
        }
    }

    // Which audiences each query lets through, for a host document and for a source's: the values behind the SQL above.
    [Test]
    public async Task EveryQuery_ReturnsExactlyTheServedDocuments([Values] DocumentAudience audience)
    {
        var scope = DocumentAudienceScope.Of(audience);
        DocumentAudience[] expected = audience switch
        {
            DocumentAudience.Project => [DocumentAudience.Project, DocumentAudience.SignedIn, DocumentAudience.Public],
            DocumentAudience.SignedIn => [DocumentAudience.SignedIn, DocumentAudience.Public],
            _ => [DocumentAudience.Public]
        };
        var hostIds = expected.Select(x => 10 + (int)x).ToArray();
        var sourceIds = expected.Select(x => 20 + (int)x).ToArray();
        int[] all = [.. hostIds, .. sourceIds];
        var store = OneDocumentPerStoredAudience();
        await using var context = new DocsTestContext(store);
        var stored = store.Documents.Select(x => x.Id).ToList();
        stored.Should().HaveCount(8, "three audiences and an undefined value, each of a host document and of a source");

        (await ImportedDocumentQueries.ListForProject(context, ProjectId, scope).ToListAsync()).Select(x => x.Id).Should().BeEquivalentTo(all);
        (await ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "refunds", scope).ToListAsync()).Select(x => x.Id).Should().BeEquivalentTo(all);
        (await KnowledgeGraphService.BuildImportedDocsQuery(context, ProjectId, ["refunds"], scope, 20).ToListAsync()).Select(x => x.Id).Should().BeEquivalentTo(all);
        (await KnowledgeGraphService.BuildDocChunkHitsQuery(context, ProjectId, stored, scope).ToListAsync()).Select(x => x.Id).Should().BeEquivalentTo(all);
        (await KnowledgeGraphService.BuildAskDocChunksQuery(context, ProjectId, stored, scope).ToListAsync()).Select(x => x.Id).Should().BeEquivalentTo(all);

        var byId = new List<int>();
        foreach (var id in stored)
        {
            byId.AddRange((await ImportedDocumentQueries.ById(context, ProjectId, id, scope).ToListAsync()).Select(x => x.Id));
        }

        byId.Should().BeEquivalentTo(all);

        // Pairs belong to a source; the list-backed double cannot read the source's type of a host document.
        store.Documents.RemoveAll(x => x.KnowledgeSource == null);
        (await GetQuestionAnswersHandler.ListQuery(context, ProjectId, null, scope).ToListAsync()).Select(x => x.Id).Should().BeEquivalentTo(sourceIds);
    }

    // The search's result limit counts served documents only: a better match the call may not return takes no place.
    [Test]
    public async Task TheKeywordSearch_FiltersBeforeItsLimit()
    {
        var store = OneDocumentPerStoredAudience();
        store.Chunks.Single(x => x.Id == 10).ChunkText = "refunds and payouts";
        await using var context = new DocsTestContext(store);

        var asProject = await KnowledgeGraphService.BuildImportedDocsQuery(context, ProjectId, ["refunds", "payouts"], DocumentAudienceScope.Project, 1).ToListAsync();
        var asPublic = await KnowledgeGraphService.BuildImportedDocsQuery(context, ProjectId, ["refunds", "payouts"], DocumentAudienceScope.Public, 1).ToListAsync();

        asProject.Should().ContainSingle().Which.Id.Should().Be(10, "it holds both terms");
        asPublic.Should().ContainSingle().Which.Id.Should().BeOneOf(12, 22);
    }

    // The REST reads serve the project audience: a caller who can read the project loses nothing.
    [Test]
    public async Task TheRestReads_ServeEveryAudience()
    {
        var factory = OneDocumentPerStoredAudience().Factory().Object;

        var list = await new GetImportedDocumentsHandler(factory, TestAudiences.Project).Handle(new GetImportedDocumentsQuery(ProjectId), CancellationToken.None);
        var one = await new GetImportedDocumentHandler(factory, TestAudiences.Project).Handle(new GetImportedDocumentQuery(ProjectId, 20), CancellationToken.None);

        list.Documents.Select(x => x.Id).Should().BeEquivalentTo([10, 11, 12, 20, 21, 22]);
        one.Document!.Id.Should().Be(20);
    }

    // Nothing caches an audience: a source made public is served to a public caller by the next call, and one taken back is
    // not, in the list, in the keyword search and in the chunks.
    [Test]
    public async Task AChangedAudienceOfASource_HoldsFromTheNextCall()
    {
        var store = OneDocumentPerStoredAudience();
        var source = store.Documents.Single(x => x.Id == 20).KnowledgeSource!;
        var handler = new GetImportedDocumentsHandler(store.Factory().Object, TestAudiences.Of(DocumentAudience.Public));

        async Task<List<int>> ServedAsync()
        {
            await using var context = new DocsTestContext(store);
            var listed = (await handler.Handle(new GetImportedDocumentsQuery(ProjectId), CancellationToken.None)).Documents.Select(x => x.Id).ToList();
            var found = await KnowledgeGraphService.BuildImportedDocsQuery(context, ProjectId, ["refunds"], DocumentAudienceScope.Public, 50).ToListAsync();
            var chunks = await context.McpDocChunks.WhereServed(DocumentAudienceScope.Public).ToListAsync();
            found.Select(x => x.Id).Should().BeEquivalentTo(listed);
            chunks.Select(x => x.Id).Should().BeEquivalentTo(listed);

            return listed;
        }

        (await ServedAsync()).Should().BeEquivalentTo([12, 22]);
        source.Audience = DocumentAudience.Public;
        (await ServedAsync()).Should().BeEquivalentTo([12, 20, 22]);
        source.Audience = DocumentAudience.SignedIn;
        (await ServedAsync()).Should().BeEquivalentTo([12, 22]);
    }

    // Other vectors than document chunks carry no audience, so a narrow call may not ask for them at all.
    [Test]
    public async Task ANarrowVectorSearch_ForAnythingButDocumentChunks_IsRefused(
        [Values("GetNearestPostgresAsync", "GetNearestInMemoryAsync")] string search,
        [Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        var capture = new SqlCapture();
        await using var context = await capture.Factory().CreateDbContextAsync(CancellationToken.None);

        foreach (var ownerType in Enum.GetValues<McpEmbeddingOwnerType>().Where(x => x != McpEmbeddingOwnerType.DocChunk))
        {
            var act = () => Nearest(search, context, [DataSourceId], ProjectId, DocumentAudienceScope.Of(audience), McpEmbeddingOwnerType.DocChunk, ownerType);

            await act.Should().ThrowAsync<InvalidOperationException>();
        }

        capture.Commands.Should().BeEmpty();
    }

    // Generated chunks have no imported document: a call that serves documents only has no branch that lets them through.
    [Test]
    public void TheChunkQueries_LetGeneratedDocumentationThrough_ForTheProjectOnly([Values] bool sqlServer, [Values] DocumentAudience audience)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        var generated = sqlServer ? "[ImportedDocumentId] IS NULL" : "imported_document_id IS NULL";

        var sql = context.McpDocChunks
            .WhereServed(DocumentAudienceScope.Of(audience))
            .Select(x => x.Id)
            .ToQueryString();

        sql.Contains(generated, StringComparison.Ordinal).Should().Be(audience == DocumentAudience.Project, sql);
    }

    // The three statements GetNearestPostgresAsync can send: by data source and project, by project, by data source.
    [Test]
    public async Task EveryNearestNeighbourStatement_FiltersOnTheAudience_BeforeItsLimit_WithEveryValueBound(
        [Values("both", "project", "data source")] string shape,
        [Values] DocumentAudience audience)
    {
        var scope = DocumentAudienceScope.Of(audience);
        var capture = scope.DocumentsOnly ? new SqlCapture().ThenRow("0.8.0").ThenRowsAffected(0) : new SqlCapture();
        await using var context = await capture.Factory().CreateDbContextAsync(CancellationToken.None);
        int[] dataSourceIds = shape == "project" ? [] : [DataSourceId];
        int? projectId = shape == "data source" ? null : ProjectId;

        var act = () => Nearest("GetNearestPostgresAsync", context, dataSourceIds, projectId, scope, McpEmbeddingOwnerType.DocChunk);
        await act.Should().ThrowAsync<SqlCapturedException>();

        capture.Commands.Should().HaveCount(scope.DocumentsOnly ? 3 : 1, "a narrow search checks pgvector and turns its iterative scan on first");
        var sql = capture.Commands[^1];
        var parameters = capture.CommandParameters[^1];
        var limit = sql.IndexOf("ORDER BY embedding", StringComparison.Ordinal);
        var filters = Regex.Matches(sql, @"(d\.host_audience|s\.audience) = ANY\((@\w+)\)", RegexOptions.None, TimeSpan.FromSeconds(1));
        filters.Select(x => x.Groups[1].Value).Should().Equal("d.host_audience", "s.audience");
        foreach (var filter in filters.ToList())
        {
            filter.Index.Should().BeLessThan(limit, "the audience filters the search, not its top-k");
            Bound(parameters, filter.Groups[2].Value).Should().BeEquivalentTo(scope.Served.Select(x => (int)x).ToArray());
        }

        // The whole condition, not its parts: an OR in place of an AND would serve every document.
        Regex.Replace(sql, @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(1)).Should().MatchRegex(
            @"AND \(\(@\w+ AND c\.imported_document_id IS NULL\) OR \(d\.id IS NOT NULL AND \(\(d\.knowledge_source_id IS NULL AND d\.host_audience = ANY\(@\w+\)\) OR \(s\.id IS NOT NULL AND s\.disabled_time IS NULL AND s\.audience = ANY\(@\w+\)\)\)\)\)\)\) ORDER BY embedding");

        var generated = Regex.Match(sql, @"\((@\w+) AND c\.imported_document_id IS NULL\)", RegexOptions.None, TimeSpan.FromSeconds(1));
        generated.Success.Should().BeTrue(sql);
        generated.Index.Should().BeLessThan(limit);
        Bound(parameters, generated.Groups[1].Value).Should().Be(audience == DocumentAudience.Project);
    }

    [Test]
    public async Task OnSqlServer_TheVectorScan_FiltersOnTheAudience([Values] DocumentAudience audience)
    {
        var capture = SqlCapture.OnSqlServer();

        await Service(capture).GetRelevantDocChunksAsync(ProjectId, "refunds", DocumentAudienceScope.Of(audience), topK: 3);

        var sql = capture.Commands.Should().ContainSingle().Subject;
        sql.Should().Contain("FROM [beacon].[McpEmbeddings]").And.Contain("[HostAudience]").And.Contain(".[Audience]");
        sql.Contains("[ImportedDocumentId] IS NULL", StringComparison.Ordinal).Should().Be(audience == DocumentAudience.Project);
    }

    // Tables, columns, generated sections and their vectors are never asked for, so there is nothing to filter out later.
    [Test]
    public async Task ANarrowSearch_ReadsImportedDocumentsAndNothingElse([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        var capture = new SqlCapture().ThenNoRows().ThenRow("0.8.0").ThenRowsAffected(0).ThenNoRows();

        var results = await Service(capture).SearchProjectAsync("refunds", ProjectId, DocumentAudienceScope.Of(audience));

        results.Should().BeEmpty();
        capture.Commands.Should().HaveCount(4, "the keyword search of imported documents, the pgvector check and setting, then the search of their vectors");
        capture.Commands[0].Should().Contain("project_imported_documents");
        capture.Commands[3].Should().Contain("FROM mcp_embeddings");
        capture.CommandParameters[3].Values.OfType<int[]>().Should().ContainEquivalentOf(new[] { (int)McpEmbeddingOwnerType.DocChunk });
        foreach (var sql in capture.Commands)
        {
            sql.Should().NotContain("database_metadata")
                .And.NotContain("column_metadata")
                .And.NotContain("project_documentation")
                .And.NotContain("project_data_sources");
        }
    }

    // The setting is local to the search's own transaction, and in force before the statement it is for.
    [Test]
    public async Task ANarrowVectorSearch_ScansTheIndexIteratively_InsideOneTransaction([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        var capture = new SqlCapture().ThenRow("0.8.1").ThenRowsAffected(0).ThenNoRowsOf(EmbeddingColumns);

        await Service(capture).GetRelevantDocChunksAsync(ProjectId, "refunds", DocumentAudienceScope.Of(audience), topK: 3);

        capture.Timeline.Should().HaveCount(5);
        capture.Timeline[0].Should().Be(SqlCapture.TransactionBegun);
        capture.Timeline[1].TrimEnd().Should().Be(PgvectorIterativeScan.VersionSql);
        capture.Timeline[2].Should().Be("SET LOCAL hnsw.iterative_scan = strict_order");
        capture.Timeline[3].Should().Contain("ORDER BY embedding");
        capture.Timeline[4].Should().Be(SqlCapture.TransactionCommitted);
    }

    [Test]
    public async Task AProjectVectorSearch_ChangesNoSetting()
    {
        var capture = new SqlCapture().ThenNoRows();

        await Service(capture).GetRelevantDocChunksAsync(ProjectId, "refunds", DocumentAudienceScope.Project, topK: 3);

        capture.Timeline.Should().ContainSingle().Which.Should().Contain("ORDER BY embedding");
    }

    [TestCase("0.8.0", true)]
    [TestCase("0.8", true)]
    [TestCase("0.10.2", true)]
    [TestCase("1.0.0", true)]
    [TestCase("0.7.4", false)]
    [TestCase("0.5.0", false)]
    [TestCase("", false)]
    [TestCase("newest", false)]
    [TestCase(null, false)]
    public void IterativeScans_NeedPgvector08(string? installed, bool supported)
    {
        PgvectorIterativeScan.Supports(installed).Should().Be(supported);
    }

    // A search that fell back to keywords would look complete: the caller gets an error, without the version, and the log
    // tells the operator what to do.
    [Test]
    public async Task OnAnOlderPgvector_ANarrowSearchFails_AndNeverReturnsAShortResult([Values] bool ask, [Values] bool missing)
    {
        var capture = new SqlCapture();
        if (!ask)
        {
            capture.ThenNoRows();
        }

        capture = missing ? capture.ThenNoRows() : capture.ThenRow("0.7.4");
        var logs = new LogRecorder();
        var service = Service(capture, logs.For<KnowledgeGraphService>());

        var act = async () =>
        {
            if (ask)
            {
                await service.GetRelevantDocChunksAsync(ProjectId, "refunds", DocumentAudienceScope.Public, topK: 3);
            }
            else
            {
                await service.SearchProjectAsync("refunds", ProjectId, DocumentAudienceScope.Public);
            }
        };

        var thrown = (await act.Should().ThrowAsync<PgvectorTooOldException>()).Which;
        thrown.Should().BeAssignableTo<BeaconException>("the tools hand its message to the caller");
        thrown.Message.Should().Contain("newer version of pgvector").And.NotContain("0.7.4");
        capture.Commands.Should().NotContain(x => x.Contains("mcp_embeddings", StringComparison.Ordinal), "the search does not run");
        var error = logs.Entries.Should().ContainSingle(x => x.Level == LogLevel.Error).Subject;
        error.Message.Should().Contain(missing ? "none" : "0.7.4").And.Contain("ALTER EXTENSION vector UPDATE");
    }

    // What GetNearestPostgresAsync reads, content_hash included for when its raw SQL selects it.
    private static readonly string[] EmbeddingColumns =
    [
        "id", "data_source_id", "project_id", "owner_type", "owner_id", "embedding_bytes", "model", "dimensions",
        "embedding_version", "content_hash", "created_time"
    ];

    private static IEnumerable<(string Name, string Sql)> Queries(BeaconContext context, DocumentAudienceScope scope)
    {
        yield return ("list", ImportedDocumentQueries.ListForProject(context, ProjectId, scope).ToQueryString());
        yield return ("by id", ImportedDocumentQueries.ById(context, ProjectId, 11, scope).ToQueryString());
        yield return ("by path or title", ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "README.md", scope).ToQueryString());
        yield return ("question answers", GetQuestionAnswersHandler.ListQuery(context, ProjectId, "refunds", scope).ToQueryString());
        yield return ("keyword search", KnowledgeGraphService.BuildImportedDocsQuery(context, ProjectId, ["refunds"], scope, 10).ToQueryString());
        yield return ("chunk hits", KnowledgeGraphService.BuildDocChunkHitsQuery(context, ProjectId, [40, 41], scope).ToQueryString());
        yield return ("ask chunks", KnowledgeGraphService.BuildAskDocChunksQuery(context, ProjectId, [40, 41], scope).ToQueryString());
    }

    private static object? Bound(IReadOnlyDictionary<string, object?> parameters, string name)
    {
        return parameters.TryGetValue(name, out var value) ? value : parameters[name.TrimStart('@')];
    }

    // Private: no caller of the service reaches every shape with every audience.
    private static Task Nearest(string search, BeaconContext context, int[] dataSourceIds, int? projectId, DocumentAudienceScope scope, params McpEmbeddingOwnerType[] ownerTypes)
    {
        var method = typeof(KnowledgeGraphService).GetMethod(search, BindingFlags.NonPublic | BindingFlags.Static);
        var types = ownerTypes.Select(x => (int)x).ToArray();

        return (Task)method!.Invoke(null, [context, new float[384], dataSourceIds, types, scope, 3, CancellationToken.None, projectId])!;
    }

    // A host document (10 + audience) and a question-and-answer source's document (20 + audience) for each stored audience,
    // and for a value that is not defined; each with one chunk of the same id. A source's document carries a host audience of
    // its own, which must not count.
    private static DocsStore OneDocumentPerStoredAudience()
    {
        var store = new DocsStore();
        var project = new Project { Id = ProjectId, Name = "Finance" };
        store.Projects.Add(project);
        foreach (var audience in new[] { DocumentAudience.Project, DocumentAudience.SignedIn, DocumentAudience.Public, (DocumentAudience)7 })
        {
            AddDocument(store, project, 10 + (int)audience, audience, null);
            AddDocument(
                store,
                project,
                20 + (int)audience,
                DocumentAudience.Public,
                new ProjectKnowledgeSource { Id = 30 + (int)audience, ProjectId = ProjectId, Name = "faq", Type = KnowledgeSourceType.QuestionAnswers, Audience = audience });
        }

        return store;
    }

    private static void AddDocument(DocsStore store, Project project, int id, DocumentAudience hostAudience, ProjectKnowledgeSource? source)
    {
        var document = new ProjectImportedDocument
        {
            Id = id,
            ProjectId = ProjectId,
            Project = project,
            SourceKey = source == null ? "docs:x" : $"qa:{source.Id}",
            Path = $"doc-{id}",
            Title = "Refunds",
            Content = "Refunds take two days.",
            ContentHash = "hash",
            HostAudience = hostAudience,
            KnowledgeSourceId = source?.Id,
            KnowledgeSource = source
        };
        store.Documents.Add(document);
        store.Chunks.Add(new McpDocChunk { Id = id, ProjectId = ProjectId, ImportedDocumentId = id, ImportedDocument = document, ChunkText = "refunds" });
    }

    private static KnowledgeGraphService Service(SqlCapture capture, ILogger<KnowledgeGraphService>? logger = null)
    {
        var settings = SettingsProviderMock.Create(new McpSettingsData { EnableSemanticRetrieval = true });

        return new KnowledgeGraphService(
            capture.Factory(),
            settings.Object,
            SettingsProviderMock.Unshared(settings.Object),
            new FakeEmbeddingService(),
            Mock.Of<ISchemaGraphService>(),
            Mock.Of<IValueGroundingService>(),
            TestConfiguredDatabases.None,
            new QueryGuardrailService(),
            logger ?? NullLogger<KnowledgeGraphService>.Instance);
    }
}
