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
        var results = await Service(semantic: false).SearchProjectAsync("refunds", ProjectId, 20, CancellationToken.None);

        var hit = results.Should().ContainSingle().Subject.Should().BeOfType<ImportedDocumentSearchResult>().Subject;
        hit.Type.Should().Be("imported_doc");
        hit.DocIdentity.Should().Be("importeddoc:11");
        hit.DocumentPath.Should().Be("123456");
        hit.DocumentTitle.Should().Be("Payments runbook");
        hit.KnowledgeSourceId.Should().Be(KnowledgeSourceId);
        hit.SourceUrl.Should().Be(PageUrl);
        hit.SourceVersion.Should().Be("7");
        hit.DataSourceName.Should().Be("Netgiro");
        hit.Description.Should().Be("Refunds take two days.");
    }

    [Test]
    public async Task KeywordArm_AHostDocument_CarriesNoSourceColumns()
    {
        var results = await Service(semantic: false).SearchProjectAsync("financing", ProjectId, 20, CancellationToken.None);

        var hit = results.Should().ContainSingle().Subject.Should().BeOfType<ImportedDocumentSearchResult>().Subject;
        hit.DocumentPath.Should().Be("README.md");
        hit.KnowledgeSourceId.Should().BeNull();
        hit.SourceUrl.Should().BeNull();
        hit.SourceVersion.Should().BeNull();
    }

    [Test]
    public async Task KeywordArm_ADocumentOfAnotherProject_IsNotFound_WhateverTheSearchTerm()
    {
        var results = await Service(semantic: false).SearchProjectAsync("elsewhere", ProjectId, 20, CancellationToken.None);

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

        var results = await Service(semantic: true).SearchProjectAsync("reimbursement", ProjectId, 20, CancellationToken.None);

        var hit = results.Should().ContainSingle().Subject.Should().BeOfType<ImportedDocumentSearchResult>().Subject;
        hit.DocIdentity.Should().Be("importeddoc:11", "the other project's identical vector is never a candidate");
        hit.DocumentPath.Should().Be("123456");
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

        var results = await Service(semantic: true).SearchProjectAsync("lending", ProjectId, 20, CancellationToken.None);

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

        var results = await Service(semantic: true).SearchProjectAsync("reimbursement", ProjectId, 20, CancellationToken.None);

        results.Should().BeEmpty("a chunk with no live document has no path to show");
    }

    [Test]
    public async Task GetDocumentation_ByPath_IsProjectScoped_ForADocumentOfAnotherProject()
    {
        await using var context = new DocsTestContext(_store);

        var inProject = await ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "123456").ToListAsync();
        var otherProjectsPath = await ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "999").ToListAsync();
        var otherProjectsTitle = await ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "Other runbook").ToListAsync();
        var byId = await ImportedDocumentQueries.ById(context, ProjectId, 19).ToListAsync();
        var listed = await ImportedDocumentQueries.ListForProject(context, ProjectId).ToListAsync();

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
            ["list"] = ImportedDocumentQueries.ListForProject(context, ProjectId).ToQueryString(),
            ["by id"] = ImportedDocumentQueries.ById(context, ProjectId, 11).ToQueryString(),
            ["by path or title"] = ImportedDocumentQueries.ByPathOrTitle(context, ProjectId, "123456").ToQueryString(),
            ["keyword search"] = KnowledgeGraphService.BuildImportedDocsQuery(context, ProjectId, ["refunds"], 10).ToQueryString(),
            ["chunk hits"] = KnowledgeGraphService.BuildDocChunkHitsQuery(context, ProjectId, [40, 41]).ToQueryString()
        };

        foreach (var (name, sql) in queries)
        {
            sql.Should().Contain(live, $"the {name} query leaves out an archived document or source");
            sql.Should().Contain(project, $"the {name} query is scoped to the asked project");
        }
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
