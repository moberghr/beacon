using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Helpers;

namespace Beacon.AI.Services.Embeddings;

/// <summary>
/// Embeds table/column metadata and validated exemplars into <c>McpEmbedding</c> (§ Architecture ②).
/// Runs as a Warp recurring job (idempotent per §6.4). Skips entirely when the local embedder is
/// unavailable or when semantic retrieval is disabled, so installs without a model file keep working
/// on the lexical fallback. Mirrors the <c>McpLearningAggregationService</c> split: interface in Core,
/// implementation here, gated by settings, one context per unit of work via <c>IDbContextFactory</c>.
/// </summary>
internal sealed class EmbeddingIndexingService(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconEmbeddingService embeddingService,
    IMcpSettingsProvider settingsProvider,
    IEmbeddingVectorColumnWriter vectorWriter,
    ILogger<EmbeddingIndexingService> logger) : IEmbeddingIndexingService
{
    // The bge-small-en-v1.5 model the local ONNX embedder wraps. Persisted alongside each vector so a
    // model swap can be detected and re-indexed.
    private const string EmbeddingModelName = CurrentEmbedding.Model;

    // Bump when the embedding text-building contract (or model) changes so a re-index replaces vectors.
    private const int CurrentEmbeddingVersion = CurrentEmbedding.Version;

    public async Task ReindexAsync(CancellationToken ct = default)
    {
        if (!embeddingService.IsAvailable)
        {
            logger.LogInformation("Embedding service unavailable; skipping MCP embedding re-index.");
            return;
        }

        var settings = await settingsProvider.GetSettingsAsync(ct);
        if (!settings.EnableSemanticRetrieval)
        {
            logger.LogInformation("Semantic retrieval disabled; skipping MCP embedding re-index.");
            return;
        }

        List<int> dataSourceIds;
        {
            await using var context = await contextFactory.CreateDbContextAsync(ct);
            dataSourceIds = await context.DatabaseMetadata
                .Select(x => x.DataSourceId)
                .Distinct()
                .ToListAsync(ct);
        }

        var failed = 0;
        foreach (var dataSourceId in dataSourceIds)
        {
            try
            {
                await IndexDataSourceAsync(dataSourceId, ct);
            }
            catch (OperationCanceledException)
            {
                // Job shutdown/cancellation must unwind — do not keep issuing work for later sources.
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning("Failed to index embeddings for data source {DataSourceId} ({Failure})", dataSourceId, FailureCodes.Describe(ex));
            }
        }

        // A per-source failure must not leave the vector store silently half-populated behind a green job.
        // If EVERY source failed (e.g. an unloadable model that slipped past IsAvailable), throw so Warp
        // marks the job failed and it gets investigated (§6.4 — retries are off precisely for this reason).
        if (failed > 0 && failed == dataSourceIds.Count)
        {
            throw new InvalidOperationException(
                $"MCP embedding re-index failed for all {dataSourceIds.Count} data source(s) — vector store not populated.");
        }

        if (failed > 0)
        {
            logger.LogError("MCP embedding re-index completed with failures: {Failed} of {Total} data source(s) failed.", failed, dataSourceIds.Count);
        }
    }

    public async Task ReindexDataSourceAsync(int dataSourceId, CancellationToken ct = default)
    {
        if (!embeddingService.IsAvailable)
        {
            return;
        }

        var settings = await settingsProvider.GetSettingsAsync(ct);
        if (!settings.EnableSemanticRetrieval)
        {
            return;
        }

        await IndexDataSourceAsync(dataSourceId, ct);
    }

    private async Task IndexDataSourceAsync(int dataSourceId, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var tables = await context.DatabaseMetadata
            .Where(x => x.DataSourceId == dataSourceId)
            .Select(x =>
                new TableSource
                {
                    Id = x.Id,
                    SchemaName = x.SchemaName,
                    TableName = x.TableName,
                    TableDescription = x.TableDescription,
                    Columns = x.Columns
                        .Select(y =>
                            new ColumnSource
                            {
                                Id = y.Id,
                                ColumnName = y.ColumnName,
                                Description = y.Description
                            })
                        .ToList()
                })
            .ToListAsync(ct);

        // Retrieval-time selection now spans ALL lesson types (§ Architecture ⑧), so embed every valid
        // approved/auto-approved pattern as an Exemplar — not just CommonQuery. Patterns without an
        // ExampleQuestion (corrections, joins, doc-gaps) embed their PatternContent instead so they can be
        // ranked by masked-question similarity too. Superseded (stale) patterns are skipped: they are never
        // injected, so indexing their vectors would only waste space and risk a stale hit mapping back.
        // A pattern belongs to its project (§1.12): only the projects that link this data source contribute
        // exemplars, and each exemplar row is stamped with its own project, never another project sharing the source.
        // Archiving a project keeps its links, so an archived project is excluded here.
        var linkedProjectIds = await context.ProjectDataSources
            .Where(x => x.DataSourceId == dataSourceId)
            .Where(x => x.Project.ArchivedTime == null)
            .Select(x => x.ProjectId)
            .ToListAsync(ct);

        var exemplars = await context.McpLearnedPatterns
            .Where(x => x.DataSourceId == dataSourceId)
            .Where(x => linkedProjectIds.Contains(x.ProjectId))
            .Where(x => x.Status == McpPatternStatus.Approved || x.Status == McpPatternStatus.AutoApproved)
            .Where(x => x.SupersededAt == null)
            .Select(x =>
                new ExemplarSource
                {
                    Id = x.Id,
                    ProjectId = x.ProjectId,
                    ExampleQuestion = x.ExampleQuestion,
                    PatternContent = x.PatternContent
                })
            .ToListAsync(ct);

        // Human-verified golden eval cases for this data source (§ Part A). Indexed as GoldenCase exemplars
        // so the ask path can retrieve the nearest verified question→SQL pairs and inject them as
        // authoritative examples. Only ACTIVE cases are embedded; deactivated/deleted ones are pruned below. Each vector
        // carries its case's project (§1.12), so retrieval filters on the caller's project before taking the top k.
        var goldenCases = await context.McpEvalCases
            .Where(x => x.DataSourceId == dataSourceId)
            .Where(x => x.IsActive)
            .Select(x =>
                new GoldenCaseSource
                {
                    Id = x.Id,
                    ProjectId = x.ProjectId,
                    Question = x.Question
                })
            .ToListAsync(ct);

        var inputs = BuildEmbeddingInputs(tables, exemplars, goldenCases);

        var existing = await context.McpEmbeddings
            .Where(x => x.DataSourceId == dataSourceId)
            .ToListAsync(ct);

        // Prune stale vectors (§ Architecture ⑧): a row whose owner is no longer in the current valid set —
        // a superseded/rejected/reverted exemplar, OR a table/column that was dropped from metadata — is never
        // touched by the upsert path, so it lingers and occupies top-k slots in the NN query (which filters
        // only by data source + owner type), starving valid results. Delete every such row (exemplars AND
        // metadata) in this SAME unit of work (one SaveChanges, §5.7).
        var validExemplarIds = exemplars
            .Select(x => x.Id)
            .ToHashSet();
        var validTableIds = tables
            .Select(x => x.Id)
            .ToHashSet();
        var validColumnIds = tables
            .SelectMany(x => x.Columns)
            .Select(x => x.Id)
            .ToHashSet();
        var validGoldenIds = goldenCases
            .Select(x => x.Id)
            .ToHashSet();
        var staleRows = existing
            .Where(x =>
                (x.OwnerType == McpEmbeddingOwnerType.Exemplar && !validExemplarIds.Contains(x.OwnerId))
                || (x.OwnerType == McpEmbeddingOwnerType.MetadataTable && !validTableIds.Contains(x.OwnerId))
                || (x.OwnerType == McpEmbeddingOwnerType.MetadataColumn && !validColumnIds.Contains(x.OwnerId))
                || (x.OwnerType == McpEmbeddingOwnerType.GoldenCase && !validGoldenIds.Contains(x.OwnerId)))
            .ToList();

        // Nothing to embed AND nothing to prune → no-op (guards the empty-set case without an idle SaveChanges).
        if (inputs.Count == 0 && staleRows.Count == 0)
        {
            return;
        }

        var existingByKey = existing.ToDictionary(x => (x.OwnerType, x.OwnerId));
        var dimensions = embeddingService.Dimensions;
        var fingerprint = embeddingService.ModelFingerprint;
        var storedFingerprint = CurrentEmbedding.StoredFingerprint(fingerprint);

        var toAdd = new List<McpEmbedding>();
        // (Row, vector) pairs to push into the DB-managed pgvector column after SaveChanges assigns ids.
        var vectorWrites = new List<(McpEmbedding Row, float[] Vector)>();
        // Rows whose content hash is stored only once their vector is fully written (see below).
        var hashes = new List<(McpEmbedding Row, string Hash)>();
        var unchanged = 0;

        // Skip what is already indexed: same content hash (which covers the model's fingerprint), model, version and dimensions means the stored
        // vector is still the right one. A model or version change (or a row from before hashes were
        // stored) still re-embeds. A row from before fingerprints were stored has none of its own: its hash names the model.
        var changedInputs = new List<(EmbeddingInput Input, string Hash)>();
        foreach (var input in inputs)
        {
            var hash = EmbeddingContentHash.Compute(input.Text, fingerprint);
            if (existingByKey.TryGetValue((input.OwnerType, input.OwnerId), out var current)
                && current.ContentHash == hash
                && current.Model == EmbeddingModelName
                && current.EmbeddingVersion == CurrentEmbeddingVersion
                && (current.ModelFingerprint == storedFingerprint || current.ModelFingerprint.Length == 0)
                && current.Dimensions == dimensions)
            {
                current.ModelFingerprint = storedFingerprint;
                current.ProjectId = input.ProjectId;
                unchanged++;
                continue;
            }

            changedInputs.Add((input, hash));
        }

        if (changedInputs.Count > 0)
        {
            var texts = changedInputs
                .Select(x => x.Input.Text)
                .ToList();
            var vectors = await embeddingService.EmbedBatchAsync(texts, ct);

            var otherModelIds = changedInputs
                .Select(x => existingByKey.GetValueOrDefault((x.Input.OwnerType, x.Input.OwnerId)))
                .OfType<McpEmbedding>()
                .Where(x => !CurrentEmbedding.IsCurrent(x, storedFingerprint))
                .Select(x => x.Id)
                .ToList();
            await vectorWriter.ClearAsync(context, otherModelIds, ct);

            for (var i = 0; i < changedInputs.Count; i++)
            {
                var (input, hash) = changedInputs[i];
                var bytes = EmbeddingCodec.ToBytes(vectors[i]);

                if (existingByKey.TryGetValue((input.OwnerType, input.OwnerId), out var row))
                {
                    row.EmbeddingBytes = bytes;
                    row.Model = EmbeddingModelName;
                    row.Dimensions = dimensions;
                    row.EmbeddingVersion = CurrentEmbeddingVersion;
                    row.ModelFingerprint = storedFingerprint;
                    row.ContentHash = null;
                    // R5/C1: keeps the project stamp current on every re-index — also heals exemplar
                    // and golden-case rows indexed before ProjectId stamping existed (metadata inputs carry null).
                    row.ProjectId = input.ProjectId;
                    vectorWrites.Add((row, vectors[i]));
                    hashes.Add((row, hash));
                }
                else
                {
                    var newRow = new McpEmbedding
                    {
                        DataSourceId = dataSourceId,
                        ProjectId = input.ProjectId,
                        OwnerType = input.OwnerType,
                        OwnerId = input.OwnerId,
                        EmbeddingBytes = bytes,
                        Model = EmbeddingModelName,
                        Dimensions = dimensions,
                        EmbeddingVersion = CurrentEmbeddingVersion,
                        ModelFingerprint = storedFingerprint
                    };
                    toAdd.Add(newRow);
                    vectorWrites.Add((newRow, vectors[i]));
                    hashes.Add((newRow, hash));
                }
            }
        }

        if (toAdd.Count > 0)
        {
            await context.McpEmbeddings.AddRangeAsync(toAdd, ct);
        }

        if (staleRows.Count > 0)
        {
            context.McpEmbeddings.RemoveRange(staleRows);
        }

        await context.SaveChangesAsync(ct);

        // Populate the DB-managed pgvector column now that new rows have DB-assigned ids (PostgreSQL only;
        // no-op on SQL Server / in-memory, which cosine over the byte column instead).
        await vectorWriter.WriteAsync(
            context,
            vectorWrites.Select(x => (x.Row.Id, x.Vector)).ToList(),
            storedFingerprint,
            ct);

        // The hash is stored last: a failed vector write leaves the rows without one, so the next run
        // embeds them again instead of skipping a row whose pgvector column was never filled.
        if (hashes.Count > 0)
        {
            foreach (var (row, hash) in hashes)
            {
                row.ContentHash = hash;
            }

            await context.SaveChangesAsync(ct);
        }

        logger.LogInformation(
            "Indexed {Count} MCP embeddings for data source {DataSourceId} ({Added} new, {Unchanged} unchanged and not re-embedded, {Pruned} stale vector(s) pruned)",
            inputs.Count, dataSourceId, toAdd.Count, unchanged, staleRows.Count);
    }

    private static List<EmbeddingInput> BuildEmbeddingInputs(List<TableSource> tables, List<ExemplarSource> exemplars, List<GoldenCaseSource> goldenCases)
    {
        var inputs = new List<EmbeddingInput>();

        foreach (var table in tables)
        {
            inputs.Add(new EmbeddingInput(
                McpEmbeddingOwnerType.MetadataTable,
                table.Id,
                BuildTableText(table.SchemaName, table.TableName, table.TableDescription)));

            foreach (var column in table.Columns)
            {
                inputs.Add(new EmbeddingInput(
                    McpEmbeddingOwnerType.MetadataColumn,
                    column.Id,
                    BuildColumnText(table.TableName, column.ColumnName, column.Description)));
            }
        }

        foreach (var exemplar in exemplars)
        {
            // Prefer the natural-language ExampleQuestion; fall back to PatternContent for lessons that
            // carry no question (corrections/joins/doc-gaps) so they still get a similarity-rankable vector.
            // The owning ProjectId is stamped onto the embedding row (R5/C1) so exemplar retrieval can
            // scope the kNN by data source AND project — a shared data source must never surface another
            // project's exemplar vectors.
            inputs.Add(new EmbeddingInput(
                McpEmbeddingOwnerType.Exemplar,
                exemplar.Id,
                EmbeddingMaskingHelper.Mask(exemplar.ExampleQuestion ?? exemplar.PatternContent),
                exemplar.ProjectId));
        }

        // Golden cases embed their masked verified question (same masking as exemplars) so they rank by
        // question structure at retrieval time.
        foreach (var golden in goldenCases)
        {
            inputs.Add(new EmbeddingInput(
                McpEmbeddingOwnerType.GoldenCase,
                golden.Id,
                EmbeddingMaskingHelper.Mask(golden.Question),
                golden.ProjectId));
        }

        return inputs;
    }

    /// <summary>Deterministic table embedding text: <c>"{schema}.{table}: {description}"</c> (description omitted when blank).</summary>
    internal static string BuildTableText(string schemaName, string tableName, string? description)
    {
        var qualified = $"{schemaName}.{tableName}";
        return string.IsNullOrWhiteSpace(description)
            ? qualified
            : $"{qualified}: {description}";
    }

    /// <summary>Deterministic column embedding text: <c>"{table}.{column}: {description}"</c> (description omitted when blank).</summary>
    internal static string BuildColumnText(string tableName, string columnName, string? description)
    {
        var qualified = $"{tableName}.{columnName}";
        return string.IsNullOrWhiteSpace(description)
            ? qualified
            : $"{qualified}: {description}";
    }

    private readonly record struct EmbeddingInput(McpEmbeddingOwnerType OwnerType, int OwnerId, string Text, int? ProjectId = null);

    private sealed class TableSource
    {
        public int Id { get; set; }
        public string SchemaName { get; set; } = null!;
        public string TableName { get; set; } = null!;
        public string? TableDescription { get; set; }
        public List<ColumnSource> Columns { get; set; } = [];
    }

    private sealed class ColumnSource
    {
        public int Id { get; set; }
        public string ColumnName { get; set; } = null!;
        public string? Description { get; set; }
    }

    private sealed class ExemplarSource
    {
        public int Id { get; set; }
        public int ProjectId { get; set; }
        public string? ExampleQuestion { get; set; }
        public string PatternContent { get; set; } = null!;
    }

    private sealed class GoldenCaseSource
    {
        public int Id { get; set; }
        public int ProjectId { get; set; }
        public string Question { get; set; } = null!;
    }
}
