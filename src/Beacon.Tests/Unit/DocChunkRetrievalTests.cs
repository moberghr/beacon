using FluentAssertions;
using Beacon.Core.Services.Metadata;
using Beacon.Core.Models.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Beacon.AI.Services.Embeddings;
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// Tier-3 ⑨ regression guard for <see cref="KnowledgeGraphService.GetRelevantDocChunksAsync"/>: the query
/// must be embedded the SAME way doc chunks are indexed (RAW, not masked). Masking is a SQL-exemplar
/// technique that strips literals/numbers — using it on prose RAG puts the query vector in a different
/// representation region than the raw chunk vectors and silently degrades recall (Stage-1 finding, 2026-07-13).
/// This test seeds one chunk whose stored vector is Embed(raw question) and a decoy whose vector is
/// Embed(Mask(question)); the raw-match chunk must win. It PASSES with raw-question embedding and FAILS with
/// the masked-question bug. Runs the in-memory cosine path (non-Npgsql provider) with the deterministic
/// FakeEmbeddingService — no DB, no forbidden UseInMemoryDatabase (§4.7).
/// </summary>
[TestFixture]
public class DocChunkRetrievalTests
{
    private const int ProjectId = 3;
    private const string Question = "How many orders were placed in 2023?";
    private const string RawMatchText = "RAW_MATCH chunk";
    private const string MaskedMatchText = "MASKED_MATCH chunk";

    [Test]
    public async Task GetRelevantDocChunks_EmbedsRawQuestion_MatchingRawIndexedChunks_NotMasked()
    {
        var embedder = new FakeEmbeddingService();

        // Chunk 1's stored vector == Embed(RAW question); chunk 2's == Embed(Mask(question)). Only the
        // query-embedding representation decides which is the exact (cosine 1.0) match.
        var rawQuestionVector = await embedder.EmbedAsync(Question, CancellationToken.None);
        var maskedQuestionVector = await embedder.EmbedAsync(EmbeddingMaskingHelper.Mask(Question), CancellationToken.None);

        var chunks = new List<McpDocChunk>
        {
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = RawMatchText, SortOrder = 0 },
            new() { Id = 2, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = MaskedMatchText, SortOrder = 1 }
        };
        var embeddings = new List<McpEmbedding>
        {
            NewDocChunkEmbedding(ownerId: 1, rawQuestionVector),
            NewDocChunkEmbedding(ownerId: 2, maskedQuestionVector)
        };

        var service = BuildService(embedder, chunks, embeddings);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, topK: 1, CancellationToken.None);

        hits.Should().ContainSingle();
        hits[0].ChunkText.Should().Be(RawMatchText,
            "the query must be embedded RAW to match raw-indexed chunks — masking it would rank the MASKED_MATCH decoy first");
        hits[0].SectionType.Should().Be(ProjectDocSectionType.DataModel, "a hit carries its section's type, which says whether it can list discovered values");
    }

    [Test]
    public async Task GetRelevantDocChunks_ReturnsEachHitsSourceScoreAndMatch_InSimilarityOrder()
    {
        var embedder = new FakeEmbeddingService();
        var question = await embedder.EmbedAsync(Question, CancellationToken.None);
        var opposite = question
            .Select(x => -x)
            .ToArray();
        var half = question
            .Select((x, i) => i < question.Length / 2 ? x : 0)
            .ToArray();
        var page = Document(7, "Order runbook", "123456", "confluence:3", "https://example.atlassian.net/wiki/123456");
        var unsafePage = Document(8, "Notes", "notes.md", "docs:dir:docs", "http://example.test/notes");
        var chunks = new List<McpDocChunk>
        {
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = "Orders are immutable." },
            new() { Id = 2, ProjectId = ProjectId, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Refunds take two days." },
            new() { Id = 3, ProjectId = ProjectId, ImportedDocumentId = 8, ImportedDocument = unsafePage, ChunkText = "Unrelated." },
            new() { Id = 4, ProjectId = ProjectId, SourceSectionId = 11, ChunkText = "Unrelated too." }
        };
        var embeddings = new List<McpEmbedding>
        {
            NewDocChunkEmbedding(3, opposite),
            NewDocChunkEmbedding(2, half),
            NewDocChunkEmbedding(1, question),
            NewDocChunkEmbedding(4, opposite)
        };
        var service = BuildService(embedder, chunks, embeddings);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, topK: 5, CancellationToken.None);

        hits.Select(x => x.ChunkId).Should().Equal(1, 2, 3, 4);

        hits[0].SectionTitle.Should().Be("Data Model");
        hits[0].FromSection.Should().BeTrue();
        hits[0].DocumentTitle.Should().BeNull();
        hits[0].DocumentPath.Should().BeNull();
        hits[0].SourceKey.Should().BeNull();
        hits[0].Score.Should().BeApproximately(1, 1e-6);
        hits[0].MatchedBy.Should().Be(DocChunkMatch.Both);

        hits[1].DocumentTitle.Should().Be("Order runbook");
        hits[1].DocumentPath.Should().Be("123456");
        hits[1].SourceKey.Should().Be("confluence:3");
        hits[1].SourceLink.Should().Be("https://example.atlassian.net/wiki/123456");
        hits[1].SectionTitle.Should().BeNull();
        hits[1].FromSection.Should().BeFalse();
        hits[1].Score.Should().BeApproximately(EmbeddingCodec.Cosine(question, half), 1e-9);
        hits[1].MatchedBy.Should().Be(DocChunkMatch.Vector, "no search term (many, orders, placed, 2023) occurs in it");

        hits[2].SourceLink.Should().BeNull("only an https link is handed out");
        hits[2].Score.Should().BeApproximately(-1, 1e-6, "a weak match can be told from a strong one");

        hits[3].SectionTitle.Should().BeNull("a section is read only inside the caller's project");
        hits[3].FromSection.Should().BeTrue();
        hits[3].MayListValues.Should().BeTrue("the type of a section outside the project cannot be told");
        hits[1].MayListValues.Should().BeFalse("an imported document's chunk names no section");
    }

    // A caller below Project gets the documents its audience is served, each with its source and score, and nothing of the
    // generated documentation: a row that names a section and a document, which no writer makes, is served to nobody.
    [TestCase(DocumentAudience.SignedIn, new[] { 2, 3, 4 })]
    [TestCase(DocumentAudience.Public, new[] { 2, 4 })]
    public async Task GetRelevantDocChunks_ForANarrowAudience_CarriesTheDocumentsSourceAndScore_AndNoSection(DocumentAudience audience, int[] expected)
    {
        var embedder = new FakeEmbeddingService();
        var question = await embedder.EmbedAsync(Question, CancellationToken.None);
        var half = question
            .Select((x, i) => i < question.Length / 2 ? x : 0)
            .ToArray();
        var opposite = question
            .Select(x => -x)
            .ToArray();
        var page = Document(7, "Orders runbook", "runbook.md", "docs:dir:docs", "https://example.test/runbook", DocumentAudience.Public);
        var memberPage = Document(8, "Members", "members.md", "docs:dir:members", "http://example.test/members", DocumentAudience.SignedIn);
        var projectPage = Document(9, "Internal", "internal.md", "docs:dir:internal", "https://example.test/internal");
        var chunks = new List<McpDocChunk>
        {
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = "Orders are immutable." },
            new() { Id = 2, ProjectId = ProjectId, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Refunds take two days." },
            new() { Id = 3, ProjectId = ProjectId, ImportedDocumentId = 8, ImportedDocument = memberPage, ChunkText = "Members only." },
            new() { Id = 4, ProjectId = ProjectId, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Unrelated." },
            new() { Id = 5, ProjectId = ProjectId, ImportedDocumentId = 9, ImportedDocument = projectPage, ChunkText = "Orders, internal." },
            new() { Id = 6, ProjectId = ProjectId, SourceSectionId = 10, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Orders, of both." }
        };
        var embeddings = new List<McpEmbedding>
        {
            NewDocChunkEmbedding(4, opposite),
            NewDocChunkEmbedding(3, half),
            NewDocChunkEmbedding(2, question),
            NewDocChunkEmbedding(1, question),
            NewDocChunkEmbedding(5, question),
            NewDocChunkEmbedding(6, question)
        };
        var service = BuildService(embedder, chunks, embeddings);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Of(audience), topK: 5, CancellationToken.None);

        hits.Select(x => x.ChunkId).Should().Equal(expected);
        hits.Should().OnlyContain(x => x.SectionTitle == null && x.SectionType == null && !x.FromSection);

        hits[0].DocumentTitle.Should().Be("Orders runbook");
        hits[0].DocumentPath.Should().Be("runbook.md");
        hits[0].SourceKey.Should().Be("docs:dir:docs");
        hits[0].SourceLink.Should().Be("https://example.test/runbook");
        hits[0].Score.Should().BeApproximately(1, 1e-6);
        hits[0].MatchedBy.Should().Be(DocChunkMatch.Both, "the document's title holds a search term");
        hits[^1].Score.Should().BeApproximately(-1, 1e-6);
        if (audience == DocumentAudience.SignedIn)
        {
            hits[1].DocumentTitle.Should().Be("Members");
            hits[1].SourceLink.Should().BeNull("only an https link is handed out");
            hits[1].Score.Should().BeApproximately(EmbeddingCodec.Cosine(question, half), 1e-9);
            hits[1].MatchedBy.Should().Be(DocChunkMatch.Vector);
        }
    }

    [Test]
    public async Task GetRelevantDocChunks_AZeroStoredVectorHasNoScore_AnOrthogonalOneScoresZero([Values] DocumentAudience audience)
    {
        var service = BuildService(new FixedEmbeddingService(Axis(0)), TwoChunks(audience), [NewDocChunkEmbedding(1, Axis(1)), NewDocChunkEmbedding(2, new float[384])]);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Of(audience), topK: 5, CancellationToken.None);

        hits.Select(x => (x.ChunkId, x.Score)).Should().Equal((1, 0d), (2, null));
    }

    [Test]
    public async Task GetRelevantDocChunks_AZeroQueryVector_GivesNoHitAScore([Values] DocumentAudience audience)
    {
        var service = BuildService(new FixedEmbeddingService(new float[384]), TwoChunks(audience), [NewDocChunkEmbedding(1, Axis(1)), NewDocChunkEmbedding(2, Axis(2))]);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Of(audience), topK: 5, CancellationToken.None);

        hits.Should().HaveCount(2).And.OnlyContain(x => x.Score == null);
    }

    [Test]
    public async Task GetRelevantDocChunks_WhenEmbedderUnavailable_ReturnsEmpty()
    {
        var chunks = new List<McpDocChunk>
        {
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = RawMatchText, SortOrder = 0 }
        };
        var embeddings = new List<McpEmbedding> { NewDocChunkEmbedding(1, new float[384]) };

        var service = BuildService(new UnavailableEmbeddingService(), chunks, embeddings);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, topK: 5, CancellationToken.None);

        hits.Should().BeEmpty("no embedder => the caller falls back to char-truncated documentation");
    }

    // Two chunks the audience is served: of generated documentation for Project, of a document open to it for the others.
    private static List<McpDocChunk> TwoChunks(DocumentAudience audience)
    {
        var page = audience == DocumentAudience.Project ? null : Document(7, "Page", "page.md", "docs:dir:docs", "https://example.test/page", audience);

        return
        [
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = page == null ? 10 : 0, ImportedDocumentId = page?.Id, ImportedDocument = page, ChunkText = "First." },
            new() { Id = 2, ProjectId = ProjectId, SourceSectionId = page == null ? 10 : 0, ImportedDocumentId = page?.Id, ImportedDocument = page, ChunkText = "Second." }
        ];
    }

    private static float[] Axis(int index)
    {
        var vector = new float[384];
        vector[index] = 1;

        return vector;
    }

    private static ProjectImportedDocument Document(int id, string title, string path, string sourceKey, string sourceUrl, DocumentAudience audience = DocumentAudience.Project) =>
        new()
        {
            Id = id,
            ProjectId = ProjectId,
            Title = title,
            Path = path,
            SourceKey = sourceKey,
            SourceUrl = sourceUrl,
            HostAudience = audience,
            ContentHash = "hash",
            Content = ""
        };

    private static McpEmbedding NewDocChunkEmbedding(int ownerId, float[] vector) =>
        new()
        {
            Id = 700 + ownerId,
            DataSourceId = 0,
            ProjectId = ProjectId,
            OwnerType = McpEmbeddingOwnerType.DocChunk,
            OwnerId = ownerId,
            EmbeddingBytes = EmbeddingCodec.ToBytes(vector),
            Model = "bge-small-en-v1.5",
            Dimensions = 384,
            EmbeddingVersion = 1
        };

    private static KnowledgeGraphService BuildService(
        IBeaconEmbeddingService embedder, List<McpDocChunk> chunks, List<McpEmbedding> embeddings)
    {
        var sections = new List<ProjectDocumentationSection>
        {
            new()
            {
                Id = 10,
                SectionType = ProjectDocSectionType.DataModel,
                Title = "Data Model",
                Content = "",
                Documentation = new ProjectDocumentation { ProjectId = ProjectId }
            },
            new()
            {
                Id = 11,
                SectionType = ProjectDocSectionType.DataModel,
                Title = "Another project's section",
                Content = "",
                Documentation = new ProjectDocumentation { ProjectId = ProjectId + 1 }
            }
        };
        var context = new DocChunkContext(BuildDbSet(embeddings).Object, BuildDbSet(chunks).Object, BuildDbSet(sections).Object);

        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(context);

        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpSettingsData { EnableSemanticRetrieval = true });

        return new KnowledgeGraphService(
            factory.Object, settings.Object, SettingsProviderMock.Unshared(settings.Object), embedder, Mock.Of<ISchemaGraphService>(x => x.GetGraphAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())
                == Task.FromResult(SchemaGraph.Build(Array.Empty<TableMetadataDto>(), Array.Empty<SchemaRelationshipEdge>()))),
            Mock.Of<IValueGroundingService>(x => x.BuildValueMatchesBlockAsync(
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<ValueGroundingTable>>(), It.IsAny<McpSettingsData>(), It.IsAny<CancellationToken>())
                == Task.FromResult("")),
            TestConfiguredDatabases.None,
            new QueryGuardrailService(),
            NullLogger<KnowledgeGraphService>.Instance);
    }

    private static Mock<DbSet<T>> BuildDbSet<T>(IEnumerable<T> data) where T : class
    {
        var queryable = data.AsQueryable();
        var set = new Mock<DbSet<T>>();
        set.As<IAsyncEnumerable<T>>()
            .Setup(x => x.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
            .Returns(() => new TestAsyncEnumerator<T>(data.GetEnumerator()));
        set.As<IQueryable<T>>().Setup(x => x.Provider).Returns(new TestAsyncQueryProvider<T>(queryable.Provider));
        set.As<IQueryable<T>>().Setup(x => x.Expression).Returns(queryable.Expression);
        set.As<IQueryable<T>>().Setup(x => x.ElementType).Returns(queryable.ElementType);
        set.As<IQueryable<T>>().Setup(x => x.GetEnumerator()).Returns(() => data.GetEnumerator());
        return set;
    }

    private sealed class DocChunkContext : BeaconContext
    {
        private static readonly DbContextOptions<DocChunkContext> Options =
            new DbContextOptionsBuilder<DocChunkContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .Options;

        private readonly DbSet<McpEmbedding> _embeddings;
        private readonly DbSet<McpDocChunk> _chunks;
        private readonly DbSet<ProjectDocumentationSection> _sections;
        private DatabaseFacade? _database;

        public DocChunkContext(DbSet<McpEmbedding> embeddings, DbSet<McpDocChunk> chunks, DbSet<ProjectDocumentationSection> sections) : base(Options, "beacon")
        {
            _embeddings = embeddings;
            _chunks = chunks;
            _sections = sections;
        }

        public override DatabaseFacade Database => _database ??= new NonNpgsqlDatabaseFacade(this);

        public override DbSet<TEntity> Set<TEntity>() where TEntity : class
        {
            if (typeof(TEntity) == typeof(McpEmbedding))
            {
                return (DbSet<TEntity>)(object)_embeddings;
            }

            if (typeof(TEntity) == typeof(McpDocChunk))
            {
                return (DbSet<TEntity>)(object)_chunks;
            }

            if (typeof(TEntity) == typeof(ProjectDocumentationSection))
            {
                return (DbSet<TEntity>)(object)_sections;
            }

            return base.Set<TEntity>();
        }

        public override int SaveChanges() => 0;

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }

    private sealed class NonNpgsqlDatabaseFacade : DatabaseFacade
    {
        public NonNpgsqlDatabaseFacade(DbContext context) : base(context) { }

        public override string? ProviderName => "Microsoft.EntityFrameworkCore.SqlServer";
    }

    private sealed class FixedEmbeddingService(float[] vector) : IBeaconEmbeddingService
    {
        public int Dimensions => vector.Length;

        public bool IsAvailable => true;

        public Task<float[]> EmbedAsync(string text, CancellationToken ct) => Task.FromResult(vector);

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => vector).ToArray());
    }

    private sealed class UnavailableEmbeddingService : IBeaconEmbeddingService
    {
        public int Dimensions => 384;

        public bool IsAvailable => false;

        public Task<float[]> EmbedAsync(string text, CancellationToken ct) =>
            throw new InvalidOperationException("Embeddings unavailable");

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct) =>
            throw new InvalidOperationException("Embeddings unavailable");
    }
}
