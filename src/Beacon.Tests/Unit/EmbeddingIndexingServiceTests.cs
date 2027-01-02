using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Beacon.AI.Services.Embeddings;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Metadata;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// Unit coverage for the B4 embedding indexing job. Exercises the real upsert logic against a
/// mocked <see cref="BeaconContext"/> backed by the async-queryable doubles (no DB, no forbidden
/// <c>UseInMemoryDatabase</c> — §4.7), asserting the produced <see cref="McpEmbedding"/> rows
/// (count + owner types), the idempotent update-in-place path, and the no-op-when-unavailable
/// short-circuit. The deterministic embedding-text contract is locked by direct helper tests.
/// </summary>
[TestFixture]
public class EmbeddingIndexingServiceTests
{
    private const int ExpectedByteLength = 384 * sizeof(float);

    [Test]
    public void BuildTableText_FormatsSchemaTableAndDescription()
    {
        EmbeddingIndexingService.BuildTableText("public", "orders", "customer orders")
            .Should().Be("public.orders: customer orders");
    }

    [Test]
    public void BuildTableText_OmitsColonWhenDescriptionBlank()
    {
        EmbeddingIndexingService.BuildTableText("public", "orders", null)
            .Should().Be("public.orders");
        EmbeddingIndexingService.BuildTableText("public", "orders", "   ")
            .Should().Be("public.orders");
    }

    [Test]
    public void BuildColumnText_FormatsTableColumnAndDescription()
    {
        EmbeddingIndexingService.BuildColumnText("orders", "total", "order total in cents")
            .Should().Be("orders.total: order total in cents");
        EmbeddingIndexingService.BuildColumnText("orders", "id", null)
            .Should().Be("orders.id");
    }

    [Test]
    public async Task ReindexDataSourceAsync_EmbedsTablesColumnsAndValidatedExemplars()
    {
        var tables = new List<DatabaseMetadata>
        {
            new()
            {
                Id = 10,
                DataSourceId = 1,
                SchemaName = "public",
                TableName = "orders",
                TableDescription = "orders",
                Columns = new List<ColumnMetadata>
                {
                    new() { Id = 101, ColumnName = "id", DataType = "int", Description = "pk" },
                    new() { Id = 102, ColumnName = "total", DataType = "numeric" }
                }
            },
            new()
            {
                Id = 20,
                DataSourceId = 1,
                SchemaName = "public",
                TableName = "customers",
                Columns = new List<ColumnMetadata>
                {
                    new() { Id = 201, ColumnName = "name", DataType = "text", Description = "full name" }
                }
            }
        };

        // Retrieval-time selection now spans ALL lesson types (§ Architecture ⑧): every valid
        // approved/auto-approved pattern is embedded as an Exemplar, question OR (fallback) content.
        var patterns = new List<McpLearnedPattern>
        {
            NewPattern(500, McpPatternType.CommonQuery, McpPatternStatus.Approved, "How many orders in 2023?"),
            NewPattern(501, McpPatternType.CommonQuery, McpPatternStatus.AutoApproved, "top 5 customers"),
            // Excluded: not approved
            NewPattern(502, McpPatternType.CommonQuery, McpPatternStatus.Pending, "pending question"),
            NewPattern(503, McpPatternType.CommonQuery, McpPatternStatus.Rejected, "rejected question"),
            // Included now: non-CommonQuery type is embedded too (was excluded pre-T2-B4)
            NewPattern(504, McpPatternType.JoinPattern, McpPatternStatus.Approved, "join question"),
            // Included now: no ExampleQuestion → PatternContent is embedded instead (was excluded pre-T2-B4)
            NewPattern(505, McpPatternType.SchemaCorrection, McpPatternStatus.Approved, null),
            // Excluded: superseded (stale) lessons are never indexed
            NewStalePattern(506, McpPatternType.CommonQuery, McpPatternStatus.Approved, "stale question")
        };

        var captured = new List<McpEmbedding>();
        var service = BuildService(tables, patterns, existingEmbeddings: [], captured, removed: [], out _);

        await service.ReindexDataSourceAsync(1, CancellationToken.None);

        captured.Should().HaveCount(9);
        captured.Count(x => x.OwnerType == McpEmbeddingOwnerType.MetadataTable).Should().Be(2);
        captured.Count(x => x.OwnerType == McpEmbeddingOwnerType.MetadataColumn).Should().Be(3);
        captured.Count(x => x.OwnerType == McpEmbeddingOwnerType.Exemplar).Should().Be(4);

        captured.Where(x => x.OwnerType == McpEmbeddingOwnerType.MetadataTable)
            .Select(x => x.OwnerId).Should().BeEquivalentTo(new[] { 10, 20 });
        captured.Where(x => x.OwnerType == McpEmbeddingOwnerType.MetadataColumn)
            .Select(x => x.OwnerId).Should().BeEquivalentTo(new[] { 101, 102, 201 });
        captured.Where(x => x.OwnerType == McpEmbeddingOwnerType.Exemplar)
            .Select(x => x.OwnerId).Should().BeEquivalentTo(new[] { 500, 501, 504, 505 });

        captured.Should().OnlyContain(x =>
            x.DataSourceId == 1
            && x.Dimensions == 384
            && x.EmbeddingVersion == 1
            && x.Model == "bge-small-en-v1.5"
            && x.EmbeddingBytes.Length == ExpectedByteLength);
    }

    [Test]
    public async Task ReindexDataSourceAsync_SharedDataSource_StampsEachExemplarWithItsOwnProject_AndSkipsUnlinkedProjects()
    {
        // Projects 1 and 2 share data source 1; project 3 no longer links it but still owns a pattern on it.
        var projectA = NewPattern(600, McpPatternType.CommonQuery, McpPatternStatus.Approved, "project a question");
        var projectB = NewPattern(601, McpPatternType.CommonQuery, McpPatternStatus.Approved, "project b question");
        projectB.ProjectId = 2;
        var unlinked = NewPattern(602, McpPatternType.CommonQuery, McpPatternStatus.Approved, "unlinked question");
        unlinked.ProjectId = 3;
        var unlinkedVector = StaleVector(70, McpEmbeddingOwnerType.Exemplar, 602);

        var captured = new List<McpEmbedding>();
        var removed = new List<McpEmbedding>();
        var service = BuildService(
            tables: [],
            [projectA, projectB, unlinked],
            existingEmbeddings: [unlinkedVector],
            captured,
            removed,
            out _,
            projectLinks:
            [
                Link(1, 1),
                Link(2, 1)
            ]);

        await service.ReindexDataSourceAsync(1, CancellationToken.None);

        captured.Select(x => (x.OwnerId, x.ProjectId)).Should().BeEquivalentTo(new[] { (600, (int?)1), (601, (int?)2) });
        captured.Where(x => x.ProjectId == 2).Select(x => x.OwnerId).Should().Equal(601);
        removed.Should().Equal(unlinkedVector);
    }

    [Test]
    public async Task ReindexDataSourceAsync_AnArchivedProjectKeepsItsLink_ButContributesNoExemplars()
    {
        var live = NewPattern(610, McpPatternType.CommonQuery, McpPatternStatus.Approved, "live project question");
        var archived = NewPattern(611, McpPatternType.CommonQuery, McpPatternStatus.Approved, "archived project question");
        archived.ProjectId = 2;

        var captured = new List<McpEmbedding>();
        var service = BuildService(
            tables: [],
            [live, archived],
            existingEmbeddings: [],
            captured,
            removed: [],
            out _,
            projectLinks: [Link(1, 1), Link(2, 1, archived: true)]);

        await service.ReindexDataSourceAsync(1, CancellationToken.None);

        captured.Select(x => x.OwnerId).Should().Equal(610);
    }

    // The linked-project predicate is in the SQL of the learned-pattern read, on both providers.
    [TestCase(false, "pattern_content", "m.project_id = ANY (@linkedProjectIds)", "archived_time IS NULL")]
    [TestCase(true, "[PatternContent]", "[m].[ProjectId] IN (@linkedProjectIds1, @linkedProjectIds2)", "[ArchivedTime] IS NULL")]
    public async Task ReindexDataSourceAsync_PatternReadCarriesTheLinkedProjectPredicate_Translates(bool sqlServer, string patternColumn, string project, string live)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture())
            .ThenNoRows()
            .ThenRows([1], [2])
            .ThenNoRows()
            .ThenNoRows()
            .ThenNoRows();
        var settings = SettingsProviderMock.Create();
        var service = new EmbeddingIndexingService(
            capture.Factory(),
            new FakeEmbeddingService(),
            settings.Object,
            new FakeVectorColumnWriter(),
            NullLogger<EmbeddingIndexingService>.Instance);

        await service.ReindexDataSourceAsync(1, CancellationToken.None);

        var patternRead = capture.Commands.Should().ContainSingle(x => x.Contains(patternColumn)).Subject;
        patternRead.Should().Contain(project);
        capture.Commands[1].Should().Contain(live, "the link read counts live projects only");
    }

    [Test]
    public async Task ReindexDataSourceAsync_UpdatesExistingEmbeddingInPlace_DoesNotDuplicate()
    {
        var tables = new List<DatabaseMetadata>
        {
            new()
            {
                Id = 10,
                DataSourceId = 1,
                SchemaName = "public",
                TableName = "orders",
                TableDescription = "orders",
                Columns = new List<ColumnMetadata>()
            }
        };

        var existingRow = new McpEmbedding
        {
            Id = 99,
            DataSourceId = 1,
            OwnerType = McpEmbeddingOwnerType.MetadataTable,
            OwnerId = 10,
            EmbeddingBytes = [1, 2, 3, 4],
            Model = "stale-model",
            Dimensions = 1,
            EmbeddingVersion = 0
        };

        var captured = new List<McpEmbedding>();
        var service = BuildService(tables, patterns: [], existingEmbeddings: [existingRow], captured, removed: [], out _);

        await service.ReindexDataSourceAsync(1, CancellationToken.None);

        // The single table already had an embedding — it must be updated, never re-added.
        captured.Should().BeEmpty();
        existingRow.EmbeddingBytes.Should().HaveCount(ExpectedByteLength);
        existingRow.Model.Should().Be("bge-small-en-v1.5");
        existingRow.Dimensions.Should().Be(384);
        existingRow.EmbeddingVersion.Should().Be(1);
    }

    [Test]
    public async Task ReindexDataSourceAsync_PrunesStaleExemplarVector_RetainsValidExemplar()
    {
        // A metadata table keeps the input set non-empty so the normal upsert path runs alongside the prune.
        var tables = new List<DatabaseMetadata>
        {
            new()
            {
                Id = 10,
                DataSourceId = 1,
                SchemaName = "public",
                TableName = "orders",
                TableDescription = "orders",
                Columns = new List<ColumnMetadata>()
            }
        };

        // Only pattern 500 is currently valid (Approved, not superseded); it is the single valid exemplar.
        var patterns = new List<McpLearnedPattern>
        {
            NewPattern(500, McpPatternType.CommonQuery, McpPatternStatus.Approved, "still valid question")
        };

        // Two exemplar vectors linger from a prior index: one for the still-valid pattern (500) and one for a
        // pattern that has since been superseded/rejected/reverted (999, no longer in the valid set).
        var validExemplarRow = new McpEmbedding
        {
            Id = 71,
            DataSourceId = 1,
            OwnerType = McpEmbeddingOwnerType.Exemplar,
            OwnerId = 500,
            EmbeddingBytes = [1, 2, 3, 4],
            Model = "stale-model",
            Dimensions = 1,
            EmbeddingVersion = 0
        };
        var staleExemplarRow = new McpEmbedding
        {
            Id = 72,
            DataSourceId = 1,
            OwnerType = McpEmbeddingOwnerType.Exemplar,
            OwnerId = 999,
            EmbeddingBytes = [9, 9, 9, 9],
            Model = "stale-model",
            Dimensions = 1,
            EmbeddingVersion = 0
        };

        var captured = new List<McpEmbedding>();
        var removed = new List<McpEmbedding>();
        var service = BuildService(
            tables, patterns, existingEmbeddings: [validExemplarRow, staleExemplarRow], captured, removed, out _);

        await service.ReindexDataSourceAsync(1, CancellationToken.None);

        // The orphaned exemplar vector (OwnerId 999) is pruned; the still-valid one (OwnerId 500) is not.
        removed.Should().ContainSingle();
        removed[0].OwnerId.Should().Be(999);
        removed.Should().NotContain(x => x.OwnerId == 500);

        // The valid exemplar is refreshed in place (re-embedded), never re-added and never pruned.
        captured.Should().NotContain(x => x.OwnerType == McpEmbeddingOwnerType.Exemplar);
        validExemplarRow.Model.Should().Be("bge-small-en-v1.5");
        validExemplarRow.EmbeddingBytes.Should().HaveCount(ExpectedByteLength);
    }

    [Test]
    public async Task ReindexDataSourceAsync_PrunesVectorsForDroppedMetadataTableAndColumn()
    {
        // Current metadata: table 10 with a single column 101. Table 20 and column 102 were dropped since the
        // last index — their lingering vectors must be pruned (not just exemplars) so they can't occupy top-k
        // NN slots for a table/column that no longer exists.
        var tables = new List<DatabaseMetadata>
        {
            new()
            {
                Id = 10,
                DataSourceId = 1,
                SchemaName = "public",
                TableName = "orders",
                TableDescription = "orders",
                Columns = new List<ColumnMetadata>
                {
                    new() { Id = 101, ColumnName = "id", DataType = "int" }
                }
            }
        };

        var validTableRow = StaleVector(60, McpEmbeddingOwnerType.MetadataTable, 10);
        var validColumnRow = StaleVector(61, McpEmbeddingOwnerType.MetadataColumn, 101);
        var droppedTableRow = StaleVector(62, McpEmbeddingOwnerType.MetadataTable, 20);
        var droppedColumnRow = StaleVector(63, McpEmbeddingOwnerType.MetadataColumn, 102);

        var captured = new List<McpEmbedding>();
        var removed = new List<McpEmbedding>();
        var service = BuildService(
            tables,
            patterns: [],
            existingEmbeddings: [validTableRow, validColumnRow, droppedTableRow, droppedColumnRow],
            captured,
            removed,
            out _);

        await service.ReindexDataSourceAsync(1, CancellationToken.None);

        removed.Select(x => x.OwnerId).Should().BeEquivalentTo(new[] { 20, 102 });
        removed.Should().NotContain(x => x.OwnerId == 10 || x.OwnerId == 101);
    }

    [Test]
    public async Task ReindexDataSourceAsync_HandsPersistedRowsToPgVectorColumnWriter()
    {
        // The DB-managed pgvector column is invisible to EF, so the refreshed vector for an already-persisted
        // row must be handed to the vector-column writer keyed by that row's id — otherwise the column the
        // PostgreSQL nearest-neighbor query orders by stays NULL and semantic search returns arbitrary rows.
        var tables = new List<DatabaseMetadata>
        {
            new()
            {
                Id = 10,
                DataSourceId = 1,
                SchemaName = "public",
                TableName = "orders",
                TableDescription = "orders",
                Columns = new List<ColumnMetadata>()
            }
        };

        var existingRow = StaleVector(77, McpEmbeddingOwnerType.MetadataTable, 10);

        var writer = new FakeVectorColumnWriter();
        var service = BuildService(
            tables, patterns: [], existingEmbeddings: [existingRow], captured: [], removed: [], out _, writer);

        await service.ReindexDataSourceAsync(1, CancellationToken.None);

        writer.Writes.Should().ContainSingle();
        writer.Writes[0].Id.Should().Be(77);
        writer.Writes[0].Vector.Should().HaveCount(384);
    }

    [Test]
    public async Task PgVectorColumnWriter_WrongDimensionVector_ThrowsActionableErrorBeforeAnySql()
    {
        // Npgsql provider so the writer gets past the provider gate; the 3-dim vector must be rejected by the
        // up-front dimension check (a clear error) rather than failing opaquely in the vector(384) cast.
        await using var context = NpgsqlTestContext.Create();
        var writer = new PgVectorColumnWriter();

        var act = async () => await writer.WriteAsync(context, [(5, new float[3])], string.Empty, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*id 5*3 dimension*384*");
    }

    [Test]
    public async Task ReindexAsync_WhenEmbedderUnavailable_IsNoOpAndTouchesNoDatabase()
    {
        var factory = new Mock<IDbContextFactory<BeaconContext>>(MockBehavior.Strict);
        var service = new EmbeddingIndexingService(
            factory.Object,
            new UnavailableEmbeddingService(),
            SettingsProviderMock.Create().Object,
            new FakeVectorColumnWriter(),
            NullLogger<EmbeddingIndexingService>.Instance);

        await service.ReindexAsync(CancellationToken.None);

        factory.Verify(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private static McpLearnedPattern NewPattern(int id, McpPatternType type, McpPatternStatus status, string? question) =>
        new()
        {
            Id = id,
            DataSourceId = 1,
            ProjectId = 1,
            SchemaName = "public",
            TableName = "orders",
            PatternType = type,
            PatternContent = "content",
            Status = status,
            ExampleQuestion = question,
            ExampleSql = question == null ? null : "SELECT 1"
        };

    private static McpLearnedPattern NewStalePattern(int id, McpPatternType type, McpPatternStatus status, string? question)
    {
        var pattern = NewPattern(id, type, status, question);
        pattern.SupersededAt = DateTime.UtcNow;
        return pattern;
    }

    // A lingering embedding row from a prior index (stale model/dimensions) used to assert prune + write paths.
    private static McpEmbedding StaleVector(int id, McpEmbeddingOwnerType ownerType, int ownerId) =>
        new()
        {
            Id = id,
            DataSourceId = 1,
            OwnerType = ownerType,
            OwnerId = ownerId,
            EmbeddingBytes = [1, 2, 3, 4],
            Model = "stale-model",
            Dimensions = 1,
            EmbeddingVersion = 0
        };

    // A link to a live project; archiving a project keeps its links, so the indexer reads the project's state through it.
    private static ProjectDataSource Link(int projectId, int dataSourceId, bool archived = false)
    {
        return new ProjectDataSource
        {
            ProjectId = projectId,
            DataSourceId = dataSourceId,
            Project = new Project { Id = projectId, Name = $"project {projectId}", ArchivedTime = archived ? DateTime.UtcNow : null }
        };
    }

    private static EmbeddingIndexingService BuildService(
        List<DatabaseMetadata> tables,
        List<McpLearnedPattern> patterns,
        List<McpEmbedding> existingEmbeddings,
        List<McpEmbedding> captured,
        List<McpEmbedding> removed,
        out Mock<IDbContextFactory<BeaconContext>> factory,
        FakeVectorColumnWriter? vectorWriter = null,
        List<ProjectDataSource>? projectLinks = null,
        IBeaconEmbeddingService? embeddingService = null,
        IEmbeddingVectorColumnWriter? columnWriter = null)
    {
        var metadataSet = BuildDbSet(tables);
        var patternSet = BuildDbSet(patterns);
        // By default project 1 (every NewPattern's project) links data source 1.
        var linkSet = BuildDbSet(projectLinks ?? [Link(1, 1)]);
        var embeddingSet = BuildDbSet(existingEmbeddings);
        embeddingSet
            .Setup(x => x.AddRangeAsync(It.IsAny<IEnumerable<McpEmbedding>>(), It.IsAny<CancellationToken>()))
            .Returns((IEnumerable<McpEmbedding> entities, CancellationToken _) =>
            {
                captured.AddRange(entities);
                return Task.CompletedTask;
            });
        embeddingSet
            .Setup(x => x.RemoveRange(It.IsAny<IEnumerable<McpEmbedding>>()))
            .Callback((IEnumerable<McpEmbedding> entities) => removed.AddRange(entities));

        // The indexing service also scans golden eval cases (§ Part A); stub an empty set so these
        // exemplar-focused tests never fall through to a real DB connection.
        var goldenSet = BuildDbSet(new List<McpEvalCase>());

        var context = new IndexingTestContext(
            metadataSet.Object, patternSet.Object, embeddingSet.Object, goldenSet.Object, linkSet.Object);

        factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(context);

        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpSettingsData());

        return new EmbeddingIndexingService(
            factory.Object,
            embeddingService ?? new FakeEmbeddingService(),
            settings.Object,
            columnWriter ?? vectorWriter ?? new FakeVectorColumnWriter(),
            NullLogger<EmbeddingIndexingService>.Instance);
    }

    private sealed class FailingVectorColumnWriter : IEmbeddingVectorColumnWriter
    {
        public Task WriteAsync(BeaconContext context, IReadOnlyList<(int Id, float[] Vector)> writes, string modelFingerprint, CancellationToken ct) =>
            throw new InvalidOperationException("vector column unavailable");

        public Task ClearAsync(BeaconContext context, IReadOnlyList<int> ids, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class CountingEmbeddingService : IBeaconEmbeddingService
    {
        private readonly FakeEmbeddingService _inner = new();

        public List<string> Embedded { get; } = [];

        public int Dimensions => _inner.Dimensions;

        public bool IsAvailable => true;

        public string ModelFingerprint { get; set; } = string.Empty;

        public Task<float[]> EmbedAsync(string text, CancellationToken ct)
        {
            Embedded.Add(text);
            return _inner.EmbedAsync(text, ct);
        }

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct)
        {
            Embedded.AddRange(texts);
            return _inner.EmbedBatchAsync(texts, ct);
        }
    }

    private static DatabaseMetadata OrdersTable(string description) =>
        new()
        {
            Id = 10,
            DataSourceId = 1,
            SchemaName = "public",
            TableName = "orders",
            TableDescription = description,
            Columns = new List<ColumnMetadata> { new() { Id = 101, ColumnName = "id", DataType = "int", Description = "pk" } }
        };

    [Test]
    public async Task ReindexDataSourceAsync_UnchangedContentIsNotEmbeddedAgain_ChangedContentIs()
    {
        var embedder = new CountingEmbeddingService();
        var vectors = new FakeVectorColumnWriter();

        var firstAdded = new List<McpEmbedding>();
        var first = BuildService([OrdersTable("orders")], [], [], firstAdded, [], out _, vectors, embeddingService: embedder);
        await first.ReindexDataSourceAsync(1, CancellationToken.None);

        firstAdded.Should().HaveCount(2);
        embedder.Embedded.Should().HaveCount(2);
        firstAdded.Should().OnlyContain(x => x.ContentHash != null && x.ContentHash.Length == 64);
        var stored = firstAdded.Select(x => (x.OwnerId, x.ContentHash)).ToList();

        // Same content again: nothing is embedded and no vector is rewritten.
        embedder.Embedded.Clear();
        vectors.Writes.Clear();
        var second = BuildService([OrdersTable("orders")], [], firstAdded, [], [], out _, vectors, embeddingService: embedder);
        await second.ReindexDataSourceAsync(1, CancellationToken.None);

        embedder.Embedded.Should().BeEmpty("the stored vectors already match the content");
        vectors.Writes.Should().BeEmpty();
        firstAdded.Select(x => (x.OwnerId, x.ContentHash)).Should().BeEquivalentTo(stored);

        // A changed table description re-embeds the table only; its unchanged column is skipped.
        var third = BuildService([OrdersTable("customer orders")], [], firstAdded, [], [], out _, vectors, embeddingService: embedder);
        await third.ReindexDataSourceAsync(1, CancellationToken.None);

        embedder.Embedded.Should().Equal("public.orders: customer orders");
        vectors.Writes.Should().ContainSingle();
        firstAdded.Single(x => x.OwnerType == McpEmbeddingOwnerType.MetadataTable).ContentHash
            .Should().NotBe(stored.Single(x => x.OwnerId == 10).ContentHash);
    }

    [Test]
    public async Task ReindexDataSourceAsync_AModelOrVersionChangeStillEmbedsEverything()
    {
        var embedder = new CountingEmbeddingService();
        var added = new List<McpEmbedding>();
        await BuildService([OrdersTable("orders")], [], [], added, [], out _, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);

        embedder.Embedded.Clear();
        foreach (var row in added)
        {
            row.EmbeddingVersion = 0;
        }

        await BuildService([OrdersTable("orders")], [], added, [], [], out _, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);

        embedder.Embedded.Should().HaveCount(2);
        added.Should().OnlyContain(x => x.EmbeddingVersion == 1 && x.ContentHash != null);
    }

    [Test]
    public async Task ReindexDataSourceAsync_ADifferentModelFingerprintEmbedsEverythingAgain()
    {
        var embedder = new CountingEmbeddingService { ModelFingerprint = "model-a" };
        var added = new List<McpEmbedding>();
        await BuildService([OrdersTable("orders")], [], [], added, [], out _, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);

        embedder.Embedded.Clear();
        await BuildService([OrdersTable("orders")], [], added, [], [], out _, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);
        embedder.Embedded.Should().BeEmpty("the same fingerprint skips unchanged rows");

        added.Should().OnlyContain(x => x.ModelFingerprint == CurrentEmbedding.StoredFingerprint("model-a"));

        var vectors = new FakeVectorColumnWriter();
        for (var i = 0; i < added.Count; i++)
        {
            added[i].Id = 60 + i;
        }

        embedder.ModelFingerprint = "model-b";
        await BuildService([OrdersTable("orders")], [], added, [], [], out _, vectors, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);

        embedder.Embedded.Should().HaveCount(2);
        added.Should().OnlyContain(x => x.ModelFingerprint == CurrentEmbedding.StoredFingerprint("model-b"));
        vectors.Cleared.Should().BeEquivalentTo([60, 61], "the old model's vector goes before the row names the new one");

        vectors.Cleared.Clear();
        await BuildService([OrdersTable("customer orders")], [], added, [], [], out _, vectors, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);
        vectors.Cleared.Should().BeEmpty("a changed text keeps its vector until the new one is written");
    }

    // A row from before fingerprints were stored: its content hash already says which model made it.
    [Test]
    public async Task ReindexDataSourceAsync_ARowWithoutAFingerprint_TakesTheRunningModels_OnlyWhenItsHashProvesIt()
    {
        var embedder = new CountingEmbeddingService { ModelFingerprint = "model-a" };
        var added = new List<McpEmbedding>();
        await BuildService([OrdersTable("orders")], [], [], added, [], out _, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);
        added.ForEach(x => x.ModelFingerprint = string.Empty);

        embedder.Embedded.Clear();
        await BuildService([OrdersTable("orders")], [], added, [], [], out _, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);

        embedder.Embedded.Should().BeEmpty();
        added.Should().OnlyContain(x => x.ModelFingerprint == CurrentEmbedding.StoredFingerprint("model-a"));

        added.ForEach(x => x.ModelFingerprint = string.Empty);
        embedder.ModelFingerprint = "model-b";
        await BuildService([OrdersTable("orders")], [], added, [], [], out _, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);

        embedder.Embedded.Should().HaveCount(2);
    }

    [Test]
    public async Task ReindexDataSourceAsync_AFailedVectorWriteLeavesNoHash_SoTheRowIsEmbeddedAgain()
    {
        var added = new List<McpEmbedding>();

        var act = () => BuildService([OrdersTable("orders")], [], [], added, [], out _, columnWriter: new FailingVectorColumnWriter())
            .ReindexDataSourceAsync(1, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        added.Should().OnlyContain(x => x.ContentHash == null);

        var embedder = new CountingEmbeddingService();
        await BuildService([OrdersTable("orders")], [], added, [], [], out _, embeddingService: embedder)
            .ReindexDataSourceAsync(1, CancellationToken.None);

        embedder.Embedded.Should().HaveCount(2, "a row without a stored hash is never skipped");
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

    /// <summary>
    /// A <see cref="BeaconContext"/> whose metadata / learned-pattern / embedding sets resolve to the
    /// supplied mocked sets. SaveChanges is short-circuited — writes are observed through the mocked
    /// embedding set (AddRange capture) and in-place mutation, so no DB connection is ever opened.
    /// </summary>
    private sealed class IndexingTestContext : BeaconContext
    {
        private static readonly DbContextOptions<IndexingTestContext> Options =
            new DbContextOptionsBuilder<IndexingTestContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .Options;

        private readonly DbSet<DatabaseMetadata> _metadata;
        private readonly DbSet<McpLearnedPattern> _patterns;
        private readonly DbSet<McpEmbedding> _embeddings;
        private readonly DbSet<McpEvalCase> _goldenCases;
        private readonly DbSet<ProjectDataSource> _projectLinks;

        public IndexingTestContext(
            DbSet<DatabaseMetadata> metadata,
            DbSet<McpLearnedPattern> patterns,
            DbSet<McpEmbedding> embeddings,
            DbSet<McpEvalCase> goldenCases,
            DbSet<ProjectDataSource> projectLinks) : base(Options, "beacon")
        {
            _metadata = metadata;
            _patterns = patterns;
            _embeddings = embeddings;
            _goldenCases = goldenCases;
            _projectLinks = projectLinks;
        }

        public override DbSet<TEntity> Set<TEntity>() where TEntity : class
        {
            if (typeof(TEntity) == typeof(DatabaseMetadata))
            {
                return (DbSet<TEntity>)(object)_metadata;
            }

            if (typeof(TEntity) == typeof(McpLearnedPattern))
            {
                return (DbSet<TEntity>)(object)_patterns;
            }

            if (typeof(TEntity) == typeof(McpEmbedding))
            {
                return (DbSet<TEntity>)(object)_embeddings;
            }

            if (typeof(TEntity) == typeof(McpEvalCase))
            {
                return (DbSet<TEntity>)(object)_goldenCases;
            }

            if (typeof(TEntity) == typeof(ProjectDataSource))
            {
                return (DbSet<TEntity>)(object)_projectLinks;
            }

            return base.Set<TEntity>();
        }

        public override int SaveChanges() => 0;

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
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
