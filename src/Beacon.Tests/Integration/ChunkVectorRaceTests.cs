using System.Security.Cryptography;
using Beacon.AI.Services;
using Beacon.AI.Services.Embeddings;
using Beacon.AI.Services.Knowledge;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.PostgreSql;
using Beacon.Core.Services;
using Beacon.Core.Services.Metadata;
using Beacon.Core.Services.Security;
using Beacon.Core.Worker;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;
using NUnit.Framework;

namespace Beacon.Tests.Integration;

/// <summary>
/// A knowledge source's document deleted while its chunks are embedded leaves no vector, on a real PostgreSQL server with
/// pgvector: the rows a transaction sees and waits for cannot be shown with doubles. Needs
/// <see cref="PostgreSqlHostDataSourceMigrationTests.AdminConnectionStringEnvVar"/> (a database of its own is created and
/// dropped); inconclusive without it. Also here for the same reason: writes at the same time hand over one indexing job.
/// </summary>
[TestFixture]
public class ChunkVectorRaceTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private string? _adminConnectionString;
    private string _database = null!;
    private NpgsqlDataSource? _dataSource;
    private ServiceProvider? _provider;
    private IDbContextFactory<BeaconContext> _contexts = null!;
    private int _projectId;
    private int _sourceId;
    private int _documentId;

    [SetUp]
    public async Task SetUp()
    {
        _adminConnectionString = Environment.GetEnvironmentVariable(PostgreSqlHostDataSourceMigrationTests.AdminConnectionStringEnvVar);
        if (string.IsNullOrWhiteSpace(_adminConnectionString))
        {
            Assert.Inconclusive($"{PostgreSqlHostDataSourceMigrationTests.AdminConnectionStringEnvVar} is not set.");
        }

        _database = $"beacon_race_{Guid.NewGuid():N}";
        await ExecuteAsAdminAsync($"CREATE DATABASE \"{_database}\"");
        _dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = _database }.ConnectionString);
        _provider = BuildProvider(_dataSource);
        ServiceConfiguration.UseBeacon(_provider, createSchema: true);
        _contexts = _provider.GetRequiredService<IDbContextFactory<BeaconContext>>();
        await SeedAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        if (string.IsNullOrWhiteSpace(_adminConnectionString))
        {
            return;
        }

        if (_provider != null)
        {
            await _provider.DisposeAsync();
        }

        if (_dataSource != null)
        {
            await _dataSource.DisposeAsync();
        }

        await ExecuteAsAdminAsync($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Test]
    public async Task WithoutADelete_TheVectorIsSaved_InBothColumns_AndADeleteAfterwardsTakesIt()
    {
        await Indexing(new HookedEmbeddings()).ReindexImportedDocumentsAsync(_projectId, [_documentId], CancellationToken.None);

        (await VectorsAsync()).Should().Be(1);
        (await VectorsAsync("AND embedding IS NOT NULL")).Should().Be(1);

        await DeleteDocumentAsync();
        (await VectorsAsync()).Should().Be(0);
    }

    [Test]
    public async Task ADeleteCommittedWhileTheChunksAreEmbedded_LeavesNoVector()
    {
        var embeddings = new HookedEmbeddings { OnEmbed = DeleteDocumentAsync };

        await Indexing(embeddings).ReindexImportedDocumentsAsync(_projectId, [_documentId], CancellationToken.None);

        embeddings.Calls.Should().Be(1, "the pass had read the chunk before the delete");
        (await VectorsAsync()).Should().Be(0);
    }

    // The delete has looked for vectors, found none and deleted the chunk, but has not committed: every other transaction
    // still sees the chunk. The save has to wait for it instead of adding a vector nothing would remove.
    [Test]
    public async Task ADeleteNotYetCommittedWhenTheVectorsAreSaved_IsWaitedFor_AndLeavesNoVector()
    {
        await using var deleting = await _contexts.CreateDbContextAsync();
        IDbContextTransaction? transaction = null;
        var embeddings = new HookedEmbeddings
        {
            OnEmbed = async () =>
            {
                transaction = await deleting.Database.BeginTransactionAsync();
                (await KnowledgeSourceRemoval.TakeLiveAsync(deleting, [_sourceId], _projectId, CancellationToken.None)).Should().Be(1);
                await deleting.McpEmbeddings.Where(x => x.ProjectId == _projectId).ExecuteDeleteAsync();
                await deleting.McpDocChunks.Where(x => x.ProjectId == _projectId).ExecuteDeleteAsync();
            }
        };

        var indexing = Indexing(embeddings).ReindexImportedDocumentsAsync(_projectId, [_documentId], CancellationToken.None);
        var waited = await WaitsForALockAsync(indexing);
        await transaction!.CommitAsync();
        await transaction.DisposeAsync();
        await indexing.WaitAsync(Patience);

        (await VectorsAsync()).Should().Be(0);
        waited.Should().BeTrue("the save takes the source's row, which the delete holds");
    }

    [Test]
    public async Task WritesAtTheSameTime_HandOverOneJob_WhichIndexesThemAll()
    {
        var indexing = Indexing(new HookedEmbeddings());
        var scheduler = new CountingScheduler();
        var writer = new ImportedDocumentWriter(_contexts, SettingsProviderMock.Create(Settings()).Object, new RecordingSecurityAudit(), NullLogger<ImportedDocumentWriter>.Instance, indexing, scheduler);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(x => WriteHostDocumentAsync(writer, x)));

        results.Should().OnlyContain(x => x.IndexingPending && !x.ReindexFailed);
        scheduler.Enqueued.Should().Be(1);
        (await VectorsAsync()).Should().Be(0, "no write embedded anything");
        (await PendingAsync()).Should().HaveCount(9, "the seeded document waits too");

        await new ImportedDocumentIndexer(_contexts, indexing).RunAsync(_projectId, CancellationToken.None);

        (await PendingAsync()).Should().BeEmpty();
        (await VectorsAsync("AND embedding IS NOT NULL")).Should().Be(9);

        await WriteHostDocumentAsync(writer, 9);
        scheduler.Enqueued.Should().Be(2, "the job that ran has taken the project's mark");
        (await PendingAsync()).Should().ContainSingle();
    }

    // The whole change of model on Beacon's own schema: index, switch, search, index again.
    [Test]
    public async Task AfterAChangeOfModel_TheOldVectorsAreNotSearched_AndThePendingRunReplacesThem()
    {
        var before = new FakeEmbeddingService { ModelFingerprint = "model-a" };
        var after = new FakeEmbeddingService { ModelFingerprint = "model-b" };
        await Indexing(before).ReindexImportedDocumentsAsync(_projectId, [_documentId], CancellationToken.None);
        (await SearchAsync(before)).Should().ContainSingle();

        (await SearchAsync(after)).Should().BeEmpty();
        (await PendingAsync("model-b")).Should().Equal(_documentId);

        await Indexing(after).IndexPendingImportedDocumentsAsync(_projectId, CancellationToken.None);

        (await PendingAsync("model-b")).Should().BeEmpty();
        (await SearchAsync(after)).Should().ContainSingle();
        (await SearchAsync(before)).Should().BeEmpty();
        (await VectorsAsync("AND embedding IS NOT NULL")).Should().Be(1, "the row is rewritten, not added");
    }

    [Test]
    public async Task AVectorIsWrittenOnlyToARowOfItsOwnModel_AndClearedBeforeTheRowChangesItsModel()
    {
        await Indexing(new FakeEmbeddingService { ModelFingerprint = "model-a" }).ReindexImportedDocumentsAsync(_projectId, [_documentId], CancellationToken.None);
        await using var context = await _contexts.CreateDbContextAsync();
        var id = await context.McpEmbeddings.Where(x => x.ProjectId == _projectId).Select(x => x.Id).SingleAsync();
        var writer = new PgVectorColumnWriter();
        var vector = new float[384];
        vector[0] = 1;

        await writer.ClearAsync(context, [id], CancellationToken.None);
        (await VectorsAsync("AND embedding IS NULL")).Should().Be(1);

        await writer.WriteAsync(context, [(id, vector)], CurrentEmbedding.StoredFingerprint("model-b"), CancellationToken.None);
        (await VectorsAsync("AND embedding IS NULL")).Should().Be(1, "the row is another model's");

        await writer.WriteAsync(context, [(id, vector)], CurrentEmbedding.StoredFingerprint("model-a"), CancellationToken.None);
        (await VectorsAsync("AND embedding IS NOT NULL")).Should().Be(1);
    }

    private async Task<IReadOnlyList<DocChunkHit>> SearchAsync(FakeEmbeddingService embeddings)
    {
        var settings = SettingsProviderMock.Create(Settings());
        var service = new KnowledgeGraphService(
            _contexts,
            settings.Object,
            SettingsProviderMock.Unshared(settings.Object),
            embeddings,
            Mock.Of<ISchemaGraphService>(),
            Mock.Of<IValueGroundingService>(),
            TestConfiguredDatabases.None,
            new QueryGuardrailService(),
            NullLogger<KnowledgeGraphService>.Instance);

        return await service.GetRelevantDocChunksAsync(_projectId, "when are loans paid?", DocumentAudienceScope.Project, topK: 3, CancellationToken.None);
    }

    private Task<ImportedDocumentWriteResult> WriteHostDocumentAsync(ImportedDocumentWriter writer, int number)
    {
        return writer.WriteAsync(
            _projectId,
            [new ImportedDocumentSet($"docs:{number}", [new ImportedDocumentInput("a.md", "A", $"Loan {number} is paid monthly.", null)], ImportedDocumentRemoval.PartialSet)],
            CancellationToken.None);
    }

    private async Task<List<int>> PendingAsync(string modelFingerprint = "")
    {
        await using var context = await _contexts.CreateDbContextAsync();

        return await ImportedDocumentIndexing.PendingDocumentIdsQuery(context, _projectId, null, CurrentEmbedding.StoredFingerprint(modelFingerprint)).ToListAsync();
    }

    // True once a backend of this database waits for a lock; false when the pass ends without ever waiting.
    private async Task<bool> WaitsForALockAsync(Task indexing)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!indexing.IsCompleted && DateTime.UtcNow < deadline)
        {
            await using var command = _dataSource!.CreateCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");
            if ((long)(await command.ExecuteScalarAsync())! > 0)
            {
                return true;
            }

            await Task.Delay(20);
        }

        return false;
    }

    private async Task SeedAsync()
    {
        await using var context = await _contexts.CreateDbContextAsync();
        var project = new Project { Name = "Race" };
        context.Projects.Add(project);
        await context.SaveChangesAsync();

        var source = new ProjectKnowledgeSource { ProjectId = project.Id, Type = KnowledgeSourceType.Push, Name = "Race", PushKey = "race" };
        context.ProjectKnowledgeSources.Add(source);
        await context.SaveChangesAsync();
        _projectId = project.Id;
        _sourceId = source.Id;

        var written = await Writer().WriteAsync(
            _projectId,
            [
                new ImportedDocumentSet(
                    $"push:{_sourceId}",
                    [new ImportedDocumentInput("a.md", "A", "Loans are paid monthly.", null) { KnowledgeSourceId = _sourceId }],
                    ImportedDocumentRemoval.PartialSet)
            ],
            CancellationToken.None);
        _documentId = written.DocumentIds.Single();
    }

    private async Task DeleteDocumentAsync()
    {
        var deleted = await Writer().WriteAsync(
            _projectId,
            [
                new ImportedDocumentSet($"push:{_sourceId}", [], ImportedDocumentRemoval.PartialSet)
                {
                    RemovePaths = ["a.md"],
                    WipeRemoved = true
                }
            ],
            CancellationToken.None);
        deleted.Removed.Should().Be(1);
    }

    private ImportedDocumentWriter Writer()
    {
        return new ImportedDocumentWriter(_contexts, SettingsProviderMock.Create(Settings()).Object, new RecordingSecurityAudit(), NullLogger<ImportedDocumentWriter>.Instance);
    }

    private DocChunkIndexingService Indexing(IBeaconEmbeddingService embeddings)
    {
        return new DocChunkIndexingService(
            _contexts,
            embeddings,
            SettingsProviderMock.Create(Settings()).Object,
            new Mock<ILlmProvider>().Object,
            new PgVectorColumnWriter(),
            TestRowDataEgress.Discarding(),
            Options.Create(new McpDeploymentOptions()),
            NullLogger<DocChunkIndexingService>.Instance);
    }

    private static McpSettingsData Settings()
    {
        return new McpSettingsData { EnableSemanticRetrieval = true, EnableContextualRetrieval = false, DocChunkWindowSentences = 5, DocChunkOverlapSentences = 1 };
    }

    private async Task<long> VectorsAsync(string and = "")
    {
        await using var command = _dataSource!.CreateCommand($"SELECT count(*) FROM beacon.mcp_embeddings WHERE project_id = {_projectId} {and}");

        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task ExecuteAsAdminAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand(sql, admin);
        await command.ExecuteNonQueryAsync();
    }

    private static ServiceProvider BuildProvider(NpgsqlDataSource dataSource)
    {
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);

        // A key made for this run: AddBeaconServices refuses to start without a random one (§1.1).
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Beacon:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            })
            .Build();
        services.AddBeaconServices(configuration, x => x.AddBeaconScheduler<NoOpScheduler>())
            .UsePostgreSql(x => x.GetRequiredService<NpgsqlDataSource>());

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private sealed class HookedEmbeddings : IBeaconEmbeddingService
    {
        private readonly FakeEmbeddingService _inner = new();

        public Func<Task>? OnEmbed { get; init; }

        public int Calls { get; private set; }

        public int Dimensions => _inner.Dimensions;

        public bool IsAvailable => true;

        public Task<float[]> EmbedAsync(string text, CancellationToken ct) => _inner.EmbedAsync(text, ct);

        public async Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct)
        {
            Calls++;
            if (OnEmbed != null)
            {
                await OnEmbed();
            }

            return await _inner.EmbedBatchAsync(texts, ct);
        }
    }

    private sealed class CountingScheduler : IBeaconScheduler
    {
        private int _enqueued;

        public int Enqueued => _enqueued;

        public bool IndexesDocumentsInBackground => true;

        public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => Task.CompletedTask;

        public Task Remove(int subscriptionId, string subscriptionName) => Task.CompletedTask;

        public Task<string?> EnqueueDocumentIndexing(int projectId) => Task.FromResult<string?>($"job-{Interlocked.Increment(ref _enqueued)}");
    }

    private sealed class NoOpScheduler : IBeaconScheduler
    {
        public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => Task.CompletedTask;

        public Task Remove(int subscriptionId, string subscriptionName) => Task.CompletedTask;
    }
}
