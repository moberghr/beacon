using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Helpers;
using Beacon.Core.Models;
using Beacon.Core.Models.Metadata;
using Beacon.Core.Services;
using Beacon.Core.Services.Metadata;
using Beacon.Core.Services.Security;
using Beacon.AI.Services.Embeddings;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostDocs;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// The project search service over list-backed async doubles (no database, §4.7), on both of its arms: a knowledge source's
/// document is found only inside the asked project (§1.12) and is returned as an imported document result carrying its
/// source link, version and source id, whether the keyword arm or the semantic arm found it; a host document carries none
/// of them. The soft-delete filter is not applied by the doubles, so the archived-document rule is pinned on the SQL of
/// every query that reads documents, on both providers.
/// </summary>
[TestFixture]
public class KnowledgeSourceSearchTests
{
    private const int ProjectId = 5;
    private const int OtherProjectId = 6;
    private const int KnowledgeSourceId = 4;
    private const string PageUrl = "https://acme.atlassian.net/wiki/spaces/ENG/pages/123456/Payments+runbook";

    private DocsStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        var project = new Project { Id = ProjectId, Name = "Netgiro" };
        var other = new Project { Id = OtherProjectId, Name = "Other" };
        _store = new DocsStore();
        _store.Projects.Add(project);
        _store.Projects.Add(other);
        _store.Documents.Add(Document(1, project, "README.md", "Netgiro Platform", null));
        _store.Documents.Add(Document(11, project, "123456", "Payments runbook", PageUrl));
        _store.Documents.Add(Document(19, other, "999", "Other runbook", "https://acme.atlassian.net/wiki/x/999"));
        AddChunk(40, 11, "Refunds take two days.");
        AddChunk(41, 1, "Consumer financing overview.");
        AddChunk(42, 19, "Refunds elsewhere take a week.");
    }

    [Test]
    public async Task KeywordArm_FindsAKnowledgeSourceDocumentInTheProject_WithItsLinkVersionAndSource_AndNeverAnotherProjects()
    {
        var results = await Service(semantic: false).SearchProjectAsync("refunds", ProjectId, DocumentAudienceScope.Project, 20, CancellationToken.None);

        var hit = results.Should().ContainSingle().Subject.Should().BeOfType<ImportedDocumentSearchResult>().Subject;
        hit.Type.Should().Be("imported_doc");
        hit.DocIdentity.Should().Be("importeddoc:11");
        hit.DocumentPath.Should().Be("123456");
        hit.SourceKey.Should().Be(_store.Documents.Single(x => x.Id == 11).SourceKey);
        hit.DocumentTitle.Should().Be("Payments runbook");
        hit.KnowledgeSourceId.Should().Be(KnowledgeSourceId);
        hit.SourceUrl.Should().Be(PageUrl);
        hit.SourceVersion.Should().Be("7");
        hit.DataSourceName.Should().Be("Netgiro");
        hit.Description.Should().Be("Refunds take two days.");
    }

    // Documents are all such a caller gets, so they fill its page; next to tables and columns they get half of it.
    [TestCase(DocumentAudience.Public, 20)]
    [TestCase(DocumentAudience.SignedIn, 20)]
    [TestCase(DocumentAudience.Project, 10)]
    public async Task KeywordArm_FillsThePageOfACallerServedDocumentsOnly(DocumentAudience audience, int expected)
    {
        for (var i = 0; i < 30; i++)
        {
            AddDocumentWithChunk(100 + i, $"guide-{i:00}.md", "Invoices are sent monthly.", DocumentAudience.Public, 200 + i);
        }

        var results = await Service(semantic: false).SearchProjectAsync("invoices", ProjectId, DocumentAudienceScope.Of(audience), 20, CancellationToken.None);

        results.Should().HaveCount(expected).And.AllBeOfType<ImportedDocumentSearchResult>();
    }

    [Test]
    public async Task KeywordArm_AHostDocument_CarriesNoSourceColumns()
    {
        var results = await Service(semantic: false).SearchProjectAsync("financing", ProjectId, DocumentAudienceScope.Project, 20, CancellationToken.None);

        var hit = results.Should().ContainSingle().Subject.Should().BeOfType<ImportedDocumentSearchResult>().Subject;
        hit.DocumentPath.Should().Be("README.md");
        hit.KnowledgeSourceId.Should().BeNull();
        hit.SourceUrl.Should().BeNull();
        hit.SourceVersion.Should().BeNull();
    }

    [Test]
    public async Task KeywordArm_ADocumentOfAnotherProject_IsNotFound_WhateverTheSearchTerm()
    {
        var results = await Service(semantic: false).SearchProjectAsync("elsewhere", ProjectId, DocumentAudienceScope.Project, 20, CancellationToken.None);

        results.Should().BeEmpty();
    }

    [Test]
    public async Task SemanticArm_FindsAKnowledgeSourceDocumentTheKeywordsMiss_WithItsLinkVersionAndSource()
    {
        // "reimbursement" is in no title, path or chunk text: only the vector ties it to the refunds chunk.
        var embedder = new FakeEmbeddingService();
        var vector = await embedder.EmbedAsync("reimbursement", CancellationToken.None);
        AddEmbedding(40, ProjectId, vector);
        AddEmbedding(42, OtherProjectId, vector);

        var results = await Service(semantic: true).SearchProjectAsync("reimbursement", ProjectId, DocumentAudienceScope.Project, 20, CancellationToken.None);

        var hit = results.Should().ContainSingle().Subject.Should().BeOfType<ImportedDocumentSearchResult>().Subject;
        hit.DocIdentity.Should().Be("importeddoc:11", "the other project's identical vector is never a candidate");
        hit.DocumentPath.Should().Be("123456");
        hit.SourceKey.Should().Be(_store.Documents.Single(x => x.Id == 11).SourceKey);
        hit.DocumentTitle.Should().Be("Payments runbook");
        hit.KnowledgeSourceId.Should().Be(KnowledgeSourceId);
        hit.SourceUrl.Should().Be(PageUrl);
        hit.SourceVersion.Should().Be("7");
    }

    [Test]
    public async Task SemanticArm_AChunkOfAHostDocument_MapsWithoutSourceColumns()
    {
        var embedder = new FakeEmbeddingService();
        var vector = await embedder.EmbedAsync("lending", CancellationToken.None);
        AddEmbedding(41, ProjectId, vector);

        var results = await Service(semantic: true).SearchProjectAsync("lending", ProjectId, DocumentAudienceScope.Project, 20, CancellationToken.None);

        var hit = results.Should().ContainSingle().Subject.Should().BeOfType<ImportedDocumentSearchResult>().Subject;
        hit.DocumentPath.Should().Be("README.md");
        hit.KnowledgeSourceId.Should().BeNull();
        hit.SourceUrl.Should().BeNull();
    }

    [Test]
    public async Task SemanticArm_AChunkOfADocumentTheProjectNoLongerHolds_IsLeftOut()
    {
        // The chunk's document is gone from the project (archived: the join's soft-delete filter nulls its columns).
        var embedder = new FakeEmbeddingService();
        var vector = await embedder.EmbedAsync("reimbursement", CancellationToken.None);
        AddEmbedding(40, ProjectId, vector);
        _store.Chunks.Single(x => x.Id == 40).ImportedDocument = null;

        var results = await Service(semantic: true).SearchProjectAsync("reimbursement", ProjectId, DocumentAudienceScope.Project, 20, CancellationToken.None);

        results.Should().BeEmpty("a chunk with no live document has no path to show");
    }

    // The audience filters the nearest-neighbour search itself: with room for one hit, a nearer vector the call may not
    // return does not take the place of the one it may.
    [Test]
    public async Task SemanticArm_ANearerDocumentOfANarrowerAudience_DoesNotDisplaceAPublicOne()
    {
        await SeedNearerProjectDocumentAndPublicOneAsync();

        var asProject = await Service(semantic: true).SearchProjectAsync("reimbursement", ProjectId, DocumentAudienceScope.Project, 1, CancellationToken.None);
        var asPublic = await Service(semantic: true).SearchProjectAsync("reimbursement", ProjectId, DocumentAudienceScope.Public, 1, CancellationToken.None);
        var chunks = await Service(semantic: true).GetRelevantDocChunksAsync(ProjectId, "reimbursement", DocumentAudienceScope.Public, topK: 1, CancellationToken.None);

        asProject.Should().ContainSingle().Which.DocIdentity.Should().Be("importeddoc:11", "the project document is nearer");
        asPublic.Should().ContainSingle().Which.DocIdentity.Should().Be("importeddoc:1");
        chunks.Should().ContainSingle().Which.ChunkText.Should().Be("Consumer financing overview.");
    }

    // A chunk that names a section and a document is no valid chunk, whoever asks: the keyword arm neither matches its text
    // nor shows it, and it takes no place in a vector search with room for one hit, though it is the nearest.
    [Test]
    public async Task AChunkNamingASectionAndADocument_IsFoundByNoArm_AndDisplacesNoOther([Values] DocumentAudience audience)
    {
        var scope = DocumentAudienceScope.Of(audience);
        AddDocumentWithChunk(12, "faq.md", "Zebra crossings.", DocumentAudience.Public, 43);
        AddDocumentWithChunk(13, "guide.md", "Invoices are sent monthly.", DocumentAudience.Public, 44);
        _store.Chunks.Single(x => x.Id == 43).SourceSectionId = 77;
        var asked = await new FakeEmbeddingService().EmbedAsync("reimbursement", CancellationToken.None);
        var farther = asked.ToArray();
        farther[0] += 1;
        AddEmbedding(43, ProjectId, asked);
        AddEmbedding(44, ProjectId, farther);

        var keyword = await Service(semantic: false).SearchProjectAsync("zebra", ProjectId, scope, 20, CancellationToken.None);
        var byPath = await Service(semantic: false).SearchProjectAsync("faq zebra", ProjectId, scope, 20, CancellationToken.None);
        var semantic = await Service(semantic: true).SearchProjectAsync("reimbursement", ProjectId, scope, 1, CancellationToken.None);
        var chunks = await Service(semantic: true).GetRelevantDocChunksAsync(ProjectId, "reimbursement", scope, topK: 1, CancellationToken.None);

        keyword.Should().BeEmpty();
        byPath.Should().ContainSingle("the document itself is still found by its path").Which.Description.Should().NotContain("Zebra");
        semantic.Should().ContainSingle().Which.DocIdentity.Should().Be("importeddoc:13");
        chunks.Should().ContainSingle().Which.ChunkId.Should().Be(44);
    }

    // Beacon's own hits say they come from an imported document, a host's or a knowledge source's: a hit that did not would
    // stay out of every prompt under the row-data lock.
    [Test]
    public async Task ChunkRetrieval_MarksEveryImportedDocumentsChunk_AndNoOther()
    {
        await SeedNearerProjectDocumentAndPublicOneAsync();
        _store.Chunks.Add(new McpDocChunk { Id = 50, ProjectId = ProjectId, SourceSectionId = 1, ChunkText = "generated: the payouts table", SortOrder = 0 });
        AddEmbedding(50, ProjectId, await new FakeEmbeddingService().EmbedAsync("reimbursement", CancellationToken.None));
        _store.Documents.Where(x => x.Id is 1 or 11).Select(x => x.KnowledgeSourceId == null).Should().BeEquivalentTo([true, false], "one is the host's, one a source's");

        var hits = await Service(semantic: true).GetRelevantDocChunksAsync(ProjectId, "reimbursement", DocumentAudienceScope.Project, topK: 10, CancellationToken.None);

        hits.Should().HaveCount(3);
        hits.Where(x => x.ChunkId != 50).Should().OnlyContain(x => x.FromImportedDocument && !x.MayListValues);
        hits.Single(x => x.ChunkId == 50).FromImportedDocument.Should().BeFalse();
    }

    [Test]
    public async Task ASignedInCall_ReturnsSignedInAndPublicDocuments_AndNoProjectOne_OnBothArms()
    {
        await SeedNearerProjectDocumentAndPublicOneAsync();
        AddDocumentWithChunk(12, "faq.md", "Refunds for customers.", DocumentAudience.SignedIn, 43);
        AddEmbedding(43, ProjectId, await new FakeEmbeddingService().EmbedAsync("reimbursement", CancellationToken.None));

        var keyword = await Service(semantic: false).SearchProjectAsync("refunds financing", ProjectId, DocumentAudienceScope.SignedIn, 20, CancellationToken.None);
        var semantic = await Service(semantic: true).SearchProjectAsync("reimbursement", ProjectId, DocumentAudienceScope.SignedIn, 20, CancellationToken.None);

        keyword.Select(x => x.DocIdentity).Should().BeEquivalentTo("importeddoc:1", "importeddoc:12");
        semantic.Select(x => x.DocIdentity).Should().BeEquivalentTo("importeddoc:1", "importeddoc:12");
    }

    // Generated documentation describes the project's tables: only a call for the project gets it.
    [Test]
    public async Task AGeneratedDocumentationChunk_IsReturnedForTheProjectOnly()
    {
        _store.Chunks.Add(new McpDocChunk { Id = 50, ProjectId = ProjectId, SourceSectionId = 1, ChunkText = "generated: the payouts table", SortOrder = 0 });
        AddEmbedding(50, ProjectId, await new FakeEmbeddingService().EmbedAsync("reimbursement", CancellationToken.None));

        var counts = new Dictionary<DocumentAudience, int>();
        foreach (var audience in Enum.GetValues<DocumentAudience>())
        {
            var hits = await Service(semantic: true).GetRelevantDocChunksAsync(ProjectId, "reimbursement", DocumentAudienceScope.Of(audience), topK: 5, CancellationToken.None);
            counts[audience] = hits.Count;
        }

        counts.Should().Equal(new Dictionary<DocumentAudience, int>
        {
            [DocumentAudience.Project] = 1,
            [DocumentAudience.SignedIn] = 0,
            [DocumentAudience.Public] = 0
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task APublicSource_ThatIsDisabledOrRemoved_IsServedToNobody(bool disabled)
    {
        var source = _store.Documents.Single(x => x.Id == 11).KnowledgeSource!;
        source.Audience = DocumentAudience.Public;
        await using var context = new DocsTestContext(_store);
        var live = await ImportedDocumentQueries.ById(context, ProjectId, 11, DocumentAudienceScope.Public).ToListAsync();
        var liveChunk = await context.McpDocChunks.WhereServed(DocumentAudienceScope.Public).Where(x => x.Id == 40).ToListAsync();

        if (disabled)
        {
            source.DisabledTime = DateTime.UtcNow;
        }
        else
        {
            source.Archive();
        }

        live.Should().ContainSingle();
        liveChunk.Should().ContainSingle();
        foreach (var audience in Enum.GetValues<DocumentAudience>())
        {
            var scope = DocumentAudienceScope.Of(audience);
            (await ImportedDocumentQueries.ById(context, ProjectId, 11, scope).ToListAsync()).Should().BeEmpty();
            (await context.McpDocChunks.WhereServed(scope).Where(x => x.Id == 40).ToListAsync()).Should().BeEmpty();
        }
    }

    // A knowledge source's document takes the source's audience, whatever its own column says.
    [Test]
    public async Task AKnowledgeSourcesDocument_FollowsItsSource_NotItsOwnColumn()
    {
        _store.Documents.Single(x => x.Id == 11).HostAudience = DocumentAudience.Public;
        await using var context = new DocsTestContext(_store);

        var asPublic = await ImportedDocumentQueries.ListForProject(context, ProjectId, DocumentAudienceScope.Public).ToListAsync();

        asPublic.Should().BeEmpty();
    }

    [Test]
    public async Task GetDocumentation_ByPath_IsProjectScoped_ForADocumentOfAnotherProject()
    {
        await using var context = new DocsTestContext(_store);

        var inProject = await ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "123456", DocumentAudienceScope.Project).ToListAsync();
        var otherProjectsPath = await ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "999", DocumentAudienceScope.Project).ToListAsync();
        var otherProjectsTitle = await ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "Other runbook", DocumentAudienceScope.Project).ToListAsync();
        var byId = await ImportedDocumentQueries.ById(context, ProjectId, 19, DocumentAudienceScope.Project).ToListAsync();
        var listed = await ImportedDocumentQueries.ListForProject(context, ProjectId, DocumentAudienceScope.Project).ToListAsync();

        inProject.Should().ContainSingle().Which.SourceUrl.Should().Be(PageUrl);
        otherProjectsPath.Should().BeEmpty();
        otherProjectsTitle.Should().BeEmpty();
        byId.Should().BeEmpty();
        listed.Select(x => x.Path).Should().Equal("123456", "README.md");
    }

    [TestCase(false, "archived_time IS NULL")]
    [TestCase(true, "[ArchivedTime] IS NULL")]
    public void EveryQueryThatReadsDocuments_HidesArchivedOnes_AndStaysInTheProject(bool sqlServer, string live)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        var project = sqlServer ? "[ProjectId] = @" : "project_id = @";

        var queries = new Dictionary<string, string>
        {
            ["list"] = ImportedDocumentQueries.ListForProject(context, ProjectId, DocumentAudienceScope.Project).ToQueryString(),
            ["by id"] = ImportedDocumentQueries.ById(context, ProjectId, 11, DocumentAudienceScope.Project).ToQueryString(),
            ["by path or title"] = ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "123456", DocumentAudienceScope.Project).ToQueryString(),
            ["keyword search"] = KnowledgeGraphService.BuildImportedDocsQuery(context, ProjectId, ["refunds"], DocumentAudienceScope.Project, 10).ToQueryString(),
            ["chunk hits"] = KnowledgeGraphService.BuildDocChunkHitsQuery(context, ProjectId, [40, 41], DocumentAudienceScope.Project).ToQueryString()
        };

        foreach (var (name, sql) in queries)
        {
            sql.Should().Contain(live, $"the {name} query leaves out an archived document or source");
            sql.Should().Contain(project, $"the {name} query is scoped to the asked project");
        }
    }

    // Document 11 (project audience) at exactly the question's vector, host document 1 (public) a little further away.
    private async Task SeedNearerProjectDocumentAndPublicOneAsync()
    {
        var embedder = new FakeEmbeddingService();
        var vector = await embedder.EmbedAsync("reimbursement", CancellationToken.None);
        var further = vector.ToArray();
        further[0] += 0.5f;
        AddEmbedding(40, ProjectId, vector);
        AddEmbedding(41, ProjectId, further);
        _store.Documents.Single(x => x.Id == 1).HostAudience = DocumentAudience.Public;
    }

    private void AddDocumentWithChunk(int id, string path, string text, DocumentAudience audience, int chunkId)
    {
        var document = Document(id, _store.Projects.Single(x => x.Id == ProjectId), path, path, null);
        document.HostAudience = audience;
        _store.Documents.Add(document);
        AddChunk(chunkId, id, text);
    }

    private KnowledgeGraphService Service(bool semantic)
    {
        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new SearchContext(_store));
        var settings = SettingsProviderMock.Create(new McpSettingsData { EnableSemanticRetrieval = semantic, EnableContextualRetrieval = false });

        return new KnowledgeGraphService(
            factory.Object,
            settings.Object,
            SettingsProviderMock.Unshared(settings.Object),
            new FakeEmbeddingService(),
            Mock.Of<ISchemaGraphService>(),
            Mock.Of<IValueGroundingService>(),
            TestConfiguredDatabases.None,
            new QueryGuardrailService(),
            NullLogger<KnowledgeGraphService>.Instance);
    }

    private static ProjectImportedDocument Document(int id, Project project, string path, string title, string? url)
    {
        return new ProjectImportedDocument
        {
            Id = id,
            ProjectId = project.Id,
            Project = project,
            SourceKey = url == null ? "docs:dir:docs/wiki" : $"confluence:{KnowledgeSourceId}",
            Path = path,
            Title = title,
            ContentHash = "hash",
            Content = "content",
            ImportedTime = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
            KnowledgeSourceId = url == null ? null : KnowledgeSourceId,
            KnowledgeSource = url == null ? null : LiveSource(project.Id),
            SourceUrl = url,
            SourceVersion = url == null ? null : "7"
        };
    }

    private static ProjectKnowledgeSource LiveSource(int projectId)
    {
        return new ProjectKnowledgeSource
        {
            Id = KnowledgeSourceId,
            ProjectId = projectId,
            Type = KnowledgeSourceType.Confluence,
            Name = "Wiki",
            BaseUrl = "https://acme.atlassian.net",
            SpaceKeys = "ENG",
            EncryptedCredentials = "cipher"
        };
    }

    private void AddChunk(int id, int documentId, string text)
    {
        var document = _store.Documents.Single(x => x.Id == documentId);
        _store.Chunks.Add(new McpDocChunk
        {
            Id = id,
            ProjectId = document.ProjectId,
            ImportedDocumentId = documentId,
            ImportedDocument = document,
            ChunkText = text,
            SortOrder = 0
        });
    }

    private void AddEmbedding(int chunkId, int projectId, float[] vector)
    {
        _store.Embeddings.Add(new McpEmbedding
        {
            Id = 700 + chunkId,
            DataSourceId = 0,
            ProjectId = projectId,
            OwnerType = McpEmbeddingOwnerType.DocChunk,
            OwnerId = chunkId,
            EmbeddingBytes = EmbeddingCodec.ToBytes(vector),
            Model = "bge-small-en-v1.5",
            Dimensions = 384,
            EmbeddingVersion = 1
        });
    }

    // A context over the store whose provider reads as a non-Npgsql one, so the semantic arm scores vectors in memory.
    private sealed class SearchContext(DocsStore store) : BeaconContext(Options, "beacon")
    {
        private static readonly DbContextOptions<SearchContext> Options =
            new DbContextOptionsBuilder<SearchContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .Options;

        private DatabaseFacade? _database;

        public override DatabaseFacade Database => _database ??= new NonNpgsqlFacade(this);

        public override DbSet<TEntity> Set<TEntity>()
        {
            var data = store.ListFor<TEntity>();
            var queryable = data.AsQueryable();
            var set = new Mock<DbSet<TEntity>>();
            set.As<IAsyncEnumerable<TEntity>>()
                .Setup(x => x.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
                .Returns(() => new TestAsyncEnumerator<TEntity>(data.ToList().GetEnumerator()));
            set.As<IQueryable<TEntity>>().Setup(x => x.Provider).Returns(new TestAsyncQueryProvider<TEntity>(queryable.Provider));
            set.As<IQueryable<TEntity>>().Setup(x => x.Expression).Returns(queryable.Expression);
            set.As<IQueryable<TEntity>>().Setup(x => x.ElementType).Returns(queryable.ElementType);
            set.As<IQueryable<TEntity>>().Setup(x => x.GetEnumerator()).Returns(() => data.ToList().GetEnumerator());

            return set.Object;
        }

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NonNpgsqlFacade(DbContext context) : DatabaseFacade(context)
    {
        public override string? ProviderName => "Microsoft.EntityFrameworkCore.SqlServer";
    }
}
