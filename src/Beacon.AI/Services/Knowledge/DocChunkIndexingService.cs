using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.AI.Services.Embeddings;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities.Base;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;

namespace Beacon.AI.Services.Knowledge;

/// <summary>
/// Chunks each project's latest documentation into sentence-window <see cref="McpDocChunk"/> rows, embeds
/// each chunk, and upserts the vectors into <see cref="McpEmbedding"/> (OwnerType=DocChunk, ProjectId set,
/// DataSourceId null) so the knowledge-answer path can retrieve the top-K relevant chunks (Tier-3 ⑨) instead
/// of char-truncating the whole documentation. When <c>EnableContextualRetrieval</c> is on and an LLM
/// provider is usable, each chunk is prefixed with a short LLM-generated situating blurb before embedding
/// and the blurb is stored (Tier-3 ⑩, Anthropic contextual retrieval). Only the section documentation text
/// reaches the LLM — never bulk query rows (§1.11); the text of a section that can list values discovered in the data
/// (<see cref="ProjectDocSectionTypes.ListingValues"/>) is row data, so its blurb requests are logged by the row-data egress
/// log, and while row data may not reach the provider (<c>Beacon:Mcp:ForbidRowDataToLlm</c>) its chunks get no blurb and
/// are embedded raw. Mirrors <see cref="EmbeddingIndexingService"/>: the
/// interface lives in Core, the impl here, gated by settings, one context per unit of work via
/// <see cref="IDbContextFactory{BeaconContext}"/>, OCE rethrown, all-failed surfaced as an error.
/// </summary>
internal sealed class DocChunkIndexingService(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconEmbeddingService embeddingService,
    IMcpSettingsProvider settingsProvider,
    ILlmProvider llmProvider,
    IEmbeddingVectorColumnWriter vectorWriter,
    ILlmRowDataEgress rowDataEgress,
    IOptions<McpDeploymentOptions> deploymentOptions,
    ILogger<DocChunkIndexingService> logger) : IDocChunkIndexingService
{
    /// <summary>Who the egress log names for the blurbs this background job requests.</summary>
    internal const string CallerId = "documentation-indexing";

    // Kept identical to EmbeddingIndexingService so all vectors in the shared store share a model/version
    // and a model swap re-indexes everything consistently.
    private const string EmbeddingModelName = CurrentEmbedding.Model;
    private const int CurrentEmbeddingVersion = CurrentEmbedding.Version;

    // Contextual blurbs are one or two sentences (~80 tokens); a small ceiling keeps the per-chunk cost low.
    private const int BlurbMaxTokens = 128;

    // Vectors saved in one transaction: a knowledge source's row is held for one batch at a time.
    private const int VectorSaveBatchSize = 500;

    // Chunks one step of a pending pass reads, embeds and saves: what a stopped run loses, and how long it holds the lock.
    internal const int PendingBatchSize = 200;

    // Per-project lock for every indexing run; one semaphore per project ever indexed by this process.
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> ProjectLocks = new();

    private const string BlurbSystemPrompt = """
        You situate a documentation chunk within its whole section so it can be retrieved on its own.
        Given the entire documentation section and one chunk taken from it, write a short standalone
        context — one or two sentences, at most about 80 tokens — that explains what the chunk is about
        and where it sits in the section. Answer with ONLY the situating context, no preamble, no quotes.
        """ + "\n" + PromptData.Rule;

    public string StoredModelFingerprint => CurrentEmbedding.StoredFingerprint(embeddingService.ModelFingerprint);

    public async Task ReindexAsync(CancellationToken ct)
    {
        if (!embeddingService.IsAvailable)
        {
            logger.LogInformation("Embedding service unavailable; skipping MCP doc-chunk re-index.");
            return;
        }

        List<int> projectIds;
        {
            await using var context = await contextFactory.CreateDbContextAsync(ct);
            var docProjectIds = await context.ProjectDocumentationSections
                .Select(x => x.Documentation.ProjectId)
                .Distinct()
                .ToListAsync(ct);

            // The glossary (⑪) is refreshed by this same job, so include every project that has glossary
            // terms even when it has no documentation to chunk yet — otherwise its term vectors would never
            // be (re-)embedded or pruned. Filter is deliberately NOT on IsActive: a project whose terms were
            // all deactivated must still be visited so their stale vectors get pruned.
            var glossaryProjectIds = await context.McpGlossaryTerms
                .Select(x => x.ProjectId)
                .Distinct()
                .ToListAsync(ct);

            // Host-imported documents (ExposeDocs) are chunked by the host docs sync; this job only embeds them.
            var importedProjectIds = await context.McpDocChunks
                .Where(x => x.ImportedDocumentId != null)
                .Select(x => x.ProjectId)
                .Distinct()
                .ToListAsync(ct);

            // A project whose last chunks are gone may still hold vectors a delete could not see; its pass removes them.
            var embeddedProjectIds = await context.McpEmbeddings
                .Where(x => x.OwnerType == McpEmbeddingOwnerType.DocChunk)
                .Where(x => x.ProjectId != null)
                .Select(x => x.ProjectId!.Value)
                .Distinct()
                .ToListAsync(ct);

            projectIds = docProjectIds
                .Union(glossaryProjectIds)
                .Union(importedProjectIds)
                .Union(embeddedProjectIds)
                .ToList();
        }

        var failed = 0;
        var skipped = 0;
        foreach (var projectId in projectIds)
        {
            try
            {
                // Each project under its own effective settings: its opt-out of semantic or contextual retrieval holds.
                var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId, ct);
                if (!settings.EnableSemanticRetrieval)
                {
                    skipped++;
                    continue;
                }

                await IndexProjectAsync(projectId, settings, ct);
            }
            catch (OperationCanceledException)
            {
                // Job shutdown/cancellation must unwind — do not keep issuing work for later projects.
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning("Failed to index doc chunks for project {ProjectId} ({Failure})", projectId, FailureCodes.Describe(ex));
            }
        }

        if (skipped > 0)
        {
            logger.LogInformation("Semantic retrieval disabled for {Skipped} of {Total} project(s); their doc chunks were not re-indexed.", skipped, projectIds.Count);
        }

        // A per-project failure must not leave the chunk store silently half-populated behind a green job.
        // If EVERY project failed, throw so the job is marked Failed and investigated (§6.4 — retries off).
        if (failed > 0 && failed == projectIds.Count - skipped)
        {
            throw new InvalidOperationException(
                $"MCP doc-chunk re-index failed for all {failed} indexed project(s) — chunk store not populated.");
        }

        if (failed > 0)
        {
            logger.LogError("MCP doc-chunk re-index completed with failures: {Failed} of {Total} project(s) failed.", failed, projectIds.Count);
        }
    }

    public async Task ReindexProjectAsync(int projectId, CancellationToken ct)
    {
        if (!embeddingService.IsAvailable)
        {
            return;
        }

        var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId, ct);
        if (!settings.EnableSemanticRetrieval)
        {
            return;
        }

        await IndexProjectAsync(projectId, settings, ct);
    }

    public async Task ReindexImportedDocumentsAsync(int projectId, IReadOnlyCollection<int> documentIds, CancellationToken ct)
    {
        if (!embeddingService.IsAvailable)
        {
            return;
        }

        var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId, ct);
        if (!settings.EnableSemanticRetrieval)
        {
            return;
        }

        await RunLockedAsync(projectId, () => IndexImportedDocChunksAsync(projectId, documentIds, ct), ct);
    }

    public async Task<bool> IndexesProjectAsync(int projectId, CancellationToken ct)
    {
        if (!embeddingService.IsAvailable)
        {
            return false;
        }

        var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId, ct);

        return settings.EnableSemanticRetrieval;
    }

    public async Task IndexPendingImportedDocumentsAsync(int projectId, CancellationToken ct)
    {
        if (!await IndexesProjectAsync(projectId, ct))
        {
            return;
        }

        // The lock is held for one portion at a time, so a glossary edit does not wait for a bulk load. A portion starts
        // after the last chunk of the one before it, so a chunk that got no vector is not read again in this run. A
        // portion of which nothing could be embedded ends the run: the embedder is down, not a chunk bad.
        var portion = new PendingPortion(0, 0, 0);
        var failed = 0;
        do
        {
            var afterChunkId = portion.LastChunkId;
            await RunLockedAsync(projectId, async () => portion = await IndexPendingPortionAsync(projectId, afterChunkId, ct), ct);
            failed += portion.Failed;
        }
        while (portion.Read == PendingBatchSize && portion.Failed < portion.Read);

        if (failed > 0)
        {
            throw new InvalidOperationException($"{failed} imported-document chunk(s) of project {projectId} could not be embedded.");
        }
    }

    private async Task<PendingPortion> IndexPendingPortionAsync(int projectId, int afterChunkId, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var pending = await BuildPendingChunksQuery(context, projectId, afterChunkId, StoredModelFingerprint)
            .ToListAsync(ct);
        if (pending.Count == 0)
        {
            return new PendingPortion(0, afterChunkId, 0);
        }

        var embedded = new List<(ImportedChunkSource Chunk, float[] Vector)>();
        await EmbedOrSplitAsync(projectId, pending, EmbeddingTextsOf(projectId, pending), embedded, ct);
        await SaveVectorsAsync(projectId, embedded, pending.Count, ct);

        return new PendingPortion(pending.Count, pending[^1].Id, pending.Count - embedded.Count);
    }

    // A chunk the embedder fails on must not keep the others from their vectors, in this run and every later one: a list
    // that fails is embedded in halves, down to the chunk.
    private async Task EmbedOrSplitAsync(
        int projectId,
        List<ImportedChunkSource> chunks,
        List<string> texts,
        List<(ImportedChunkSource Chunk, float[] Vector)> embedded,
        CancellationToken ct)
    {
        try
        {
            var vectors = await embeddingService.EmbedBatchAsync(texts, ct);
            embedded.AddRange(chunks.Select((x, i) => (x, vectors[i])));

            return;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (chunks.Count == 1)
            {
                logger.LogWarning("Chunk {ChunkId} of project {ProjectId} could not be embedded ({Failure}).", chunks[0].Id, projectId, FailureCodes.Describe(ex));

                return;
            }
        }

        var half = chunks.Count / 2;
        await EmbedOrSplitAsync(projectId, chunks[..half], texts[..half], embedded, ct);
        await EmbedOrSplitAsync(projectId, chunks[half..], texts[half..], embedded, ct);
    }

    private Task IndexProjectAsync(int projectId, McpSettingsData settings, CancellationToken ct)
    {
        return RunLockedAsync(projectId, () => IndexProjectUnderLockAsync(projectId, settings, ct), ct);
    }

    private static async Task RunLockedAsync(int projectId, Func<Task> run, CancellationToken ct)
    {
        // One run per project at a time in this process: a write's re-index overlapping the recurring job (or another
        // write's) would otherwise read the same rows and insert the same chunks and vectors twice. Runs in other
        // processes are not held by it; the passes below remove what such an overlap left behind.
        var projectLock = ProjectLocks.GetOrAdd(projectId, x => new SemaphoreSlim(1, 1));
        await projectLock.WaitAsync(ct);
        try
        {
            await run();
        }
        finally
        {
            projectLock.Release();
        }
    }

    private async Task IndexProjectUnderLockAsync(int projectId, McpSettingsData settings, CancellationToken ct)
    {
        // Glossary (⑪) is its own unit of work (§5.7) and is independent of whether this project has any
        // documentation to chunk, so it runs first — before the doc-chunk early-return paths below.
        await IndexGlossaryTermsAsync(projectId, ct);

        // Imported-document chunks are owned by the host docs sync (it writes and prunes them); this pass only
        // embeds the ones without a current vector. Own unit of work, independent of generated documentation.
        await IndexImportedDocumentsAsync(projectId, ct);

        await using var context = await contextFactory.CreateDbContextAsync(ct);

        // Chunk the LATEST documentation only — that is what the knowledge-answer fallback exports
        // (ExportLatestToMarkdownAsync), so retrieval and fallback stay over the same content and stale
        // generations are never indexed. A section whose generation failed holds a fixed text, not documentation: it
        // gets no chunks, and the chunks it had are pruned below with every other chunk no longer produced.
        var latestDocId = await context.ProjectDocumentations
            .Where(x => x.ProjectId == projectId)
            .OrderByDescending(x => x.GeneratedAt)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct);

        var sections = latestDocId == null
            ? []
            : await context.ProjectDocumentationSections
                .Where(x => x.ProjectDocumentationId == latestDocId.Value)
                .Where(x => x.Content != FailedDocumentationSection.Content)
                .OrderBy(x => x.SortOrder)
                .Select(x =>
                    new SectionSource
                    {
                        Id = x.Id,
                        Content = x.Content,
                        SectionType = x.SectionType
                    })
                .ToListAsync(ct);

        // Deterministic chunk set: (SourceSectionId, chunk index) is the natural key that makes the upsert
        // idempotent — re-running over unchanged content matches the same rows.
        var desired = new List<DesiredChunk>();
        foreach (var section in sections)
        {
            var chunks = DocumentChunker.Chunk(section.Content, settings.DocChunkWindowSentences, settings.DocChunkOverlapSentences);
            for (var i = 0; i < chunks.Count; i++)
            {
                desired.Add(new DesiredChunk(section.Id, i, chunks[i]));
            }
        }

        // Section chunks only — imported-document chunks (ImportedDocumentId set) must never be pruned here.
        var existingChunks = await context.McpDocChunks
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.ImportedDocumentId == null)
            .ToListAsync(ct);

        var existingEmbeddings = await context.McpEmbeddings
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.OwnerType == McpEmbeddingOwnerType.DocChunk)
            .ToListAsync(ct);

        // An overlap with a run this process does not hold may have inserted a chunk or a vector twice (no unique index
        // covers them): keep the lowest id per key and remove the rest, with the vectors of the removed chunks, in save #1.
        var duplicateChunks = ExtraRows(existingChunks, x => (x.SourceSectionId, x.SortOrder));
        var duplicateChunkIds = duplicateChunks
            .Select(x => x.Id)
            .ToHashSet();
        existingChunks = existingChunks
            .Where(x => !duplicateChunkIds.Contains(x.Id))
            .ToList();

        var duplicateEmbeddings = existingEmbeddings
            .Where(x => duplicateChunkIds.Contains(x.OwnerId))
            .Concat(ExtraRows(existingEmbeddings.Where(x => !duplicateChunkIds.Contains(x.OwnerId)), x => x.OwnerId))
            .ToList();
        var duplicateEmbeddingIds = duplicateEmbeddings
            .Select(x => x.Id)
            .ToHashSet();
        existingEmbeddings = existingEmbeddings
            .Where(x => !duplicateEmbeddingIds.Contains(x.Id))
            .ToList();

        // Nothing to embed AND nothing to prune → no-op (no idle SaveChanges).
        if (desired.Count == 0 && existingChunks.Count == 0 && duplicateEmbeddings.Count == 0)
        {
            return;
        }

        // Contextual retrieval (⑩): compute a situating blurb per chunk when enabled. A provider error on
        // any chunk falls back to a null blurb (raw chunk embedded) — the chunk is never dropped. Count the
        // blurbs that FAILED (threw) separately from those that legitimately returned blank, so a total
        // provider outage can be surfaced as an Error below rather than hidden behind a green job.
        var blurbs = new string?[desired.Count];
        var blurbFailures = 0;
        var blurbAttempts = 0;
        var existingByKey = existingChunks.ToDictionary(x => (x.SourceSectionId, x.SortOrder));
        if (settings.EnableContextualRetrieval && desired.Count > 0)
        {
            var sectionsById = sections.ToDictionary(x => x.Id);
            var forbidRowData = deploymentOptions.Value.ForbidRowDataToLlm;
            var listedValuesProvider = rowDataEgress.Track(
                llmProvider,
                new LlmRowDataScope(projectId, [], [LlmRowDataCategories.StoredDocumentation]) { CallerId = CallerId });
            for (var i = 0; i < desired.Count; i++)
            {
                var chunk = desired[i];
                var section = sectionsById[chunk.SourceSectionId];
                var listsValues = section.SectionType.ListsValues();
                if (listsValues && forbidRowData)
                {
                    // Under the row-data lock a section that can list values never reaches the provider: no blurb.
                    continue;
                }

                // An unchanged chunk keeps its stored blurb without a provider call. The chunk text is the dominant
                // input of the blurb, so a section whose other text changed but whose chunk did not keeps its blurb.
                if (existingByKey.TryGetValue((chunk.SourceSectionId, chunk.Index), out var existingRow)
                    && existingRow.ContextualBlurb != null
                    && existingRow.ChunkText == chunk.Text)
                {
                    blurbs[i] = existingRow.ContextualBlurb;
                    continue;
                }

                blurbAttempts++;
                var blurbResult = await GenerateBlurbAsync(
                    listsValues ? listedValuesProvider : llmProvider, chunk.SourceSectionId, section.Content, chunk.Text, ct);
                blurbs[i] = blurbResult.Blurb;
                if (blurbResult.Failed)
                {
                    blurbFailures++;
                }
            }
        }

        // ---- Unit of work A: upsert McpDocChunk rows keyed by (SourceSectionId, chunk index) ----
        var desiredKeys = desired
            .Select(x => (x.SourceSectionId, x.Index))
            .ToHashSet();

        // Parallel to `desired`: the persisted chunk row (existing or freshly added) for each desired chunk.
        var chunkRows = new McpDocChunk[desired.Count];
        var newChunks = new List<McpDocChunk>();
        for (var i = 0; i < desired.Count; i++)
        {
            var chunk = desired[i];
            if (existingByKey.TryGetValue((chunk.SourceSectionId, chunk.Index), out var row))
            {
                row.ChunkText = chunk.Text;
                row.ContextualBlurb = blurbs[i];
                chunkRows[i] = row;
            }
            else
            {
                var newRow = new McpDocChunk
                {
                    ProjectId = projectId,
                    SourceSectionId = chunk.SourceSectionId,
                    ChunkText = chunk.Text,
                    ContextualBlurb = blurbs[i],
                    SortOrder = chunk.Index
                };
                newChunks.Add(newRow);
                chunkRows[i] = newRow;
            }
        }

        var staleChunks = existingChunks
            .Where(x => !desiredKeys.Contains((x.SourceSectionId, x.SortOrder)))
            .ToList();
        var staleChunkIds = staleChunks
            .Select(x => x.Id)
            .ToHashSet();
        var staleEmbeddings = existingEmbeddings
            .Where(x => staleChunkIds.Contains(x.OwnerId))
            .ToList();

        if (newChunks.Count > 0)
        {
            await context.McpDocChunks.AddRangeAsync(newChunks, ct);
        }

        if (staleChunks.Count > 0)
        {
            context.McpDocChunks.RemoveRange(staleChunks);
        }

        if (staleEmbeddings.Count > 0)
        {
            context.McpEmbeddings.RemoveRange(staleEmbeddings);
        }

        if (duplicateChunks.Count > 0)
        {
            context.McpDocChunks.RemoveRange(duplicateChunks);
        }

        if (duplicateEmbeddings.Count > 0)
        {
            context.McpEmbeddings.RemoveRange(duplicateEmbeddings);
        }

        // Save #1: the DB assigns Ids to the new chunks so they can key their embedding rows, and stale
        // chunks + their vectors are pruned in the same save. Two SaveChanges in one background-job unit is
        // acceptable here precisely because the chunk Id is DB-generated yet needed as the embedding OwnerId
        // (same rationale the Tier-2 promotion path documented) — a natural key would otherwise duplicate the
        // OwnerId→row mapping the retrieval seam already relies on.
        await context.SaveChangesAsync(ct);

        LogDuplicatesRemoved(projectId, duplicateChunks.Count + duplicateEmbeddings.Count);

        // Only pruning happened (no chunks to (re-)embed) — done.
        if (desired.Count == 0)
        {
            logger.LogInformation(
                "Doc-chunk re-index for project {ProjectId}: 0 chunks; {Pruned} stale chunk(s) pruned.",
                projectId, staleChunks.Count);
            return;
        }

        // ---- Unit of work B: embed (blurb + chunk) and upsert McpEmbedding keyed by the chunk Id ----
        var texts = new List<string>(desired.Count);
        for (var i = 0; i < desired.Count; i++)
        {
            texts.Add(BuildEmbeddingText(blurbs[i], desired[i].Text));
        }

        var vectors = await embeddingService.EmbedBatchAsync(texts, ct);
        var dimensions = embeddingService.Dimensions;
        var fingerprint = StoredModelFingerprint;

        var embeddingByOwnerId = existingEmbeddings
            .Where(x => !staleChunkIds.Contains(x.OwnerId))
            .ToDictionary(x => x.OwnerId);
        var chunkRowIds = chunkRows
            .Select(x => x.Id)
            .ToHashSet();
        await ClearOtherModelVectorsAsync(context, embeddingByOwnerId.Values.Where(x => chunkRowIds.Contains(x.OwnerId)), fingerprint, ct);

        var newEmbeddings = new List<McpEmbedding>();
        // (Row, vector) pairs to push into the DB-managed pgvector column after SaveChanges assigns ids.
        var vectorWrites = new List<(McpEmbedding Row, float[] Vector)>();
        for (var i = 0; i < desired.Count; i++)
        {
            var chunkId = chunkRows[i].Id;
            var bytes = EmbeddingCodec.ToBytes(vectors[i]);

            if (embeddingByOwnerId.TryGetValue(chunkId, out var row))
            {
                row.EmbeddingBytes = bytes;
                row.Model = EmbeddingModelName;
                row.Dimensions = dimensions;
                row.EmbeddingVersion = CurrentEmbeddingVersion;
                row.ModelFingerprint = fingerprint;
                vectorWrites.Add((row, vectors[i]));
            }
            else
            {
                var newRow = new McpEmbedding
                {
                    // Doc-chunk embeddings are project-scoped; DataSourceId is unused (retrieval filters on project_id).
                    DataSourceId = null,
                    ProjectId = projectId,
                    OwnerType = McpEmbeddingOwnerType.DocChunk,
                    OwnerId = chunkId,
                    EmbeddingBytes = bytes,
                    Model = EmbeddingModelName,
                    Dimensions = dimensions,
                    EmbeddingVersion = CurrentEmbeddingVersion,
                    ModelFingerprint = fingerprint
                };
                newEmbeddings.Add(newRow);
                vectorWrites.Add((newRow, vectors[i]));
            }
        }

        if (newEmbeddings.Count > 0)
        {
            await context.McpEmbeddings.AddRangeAsync(newEmbeddings, ct);
        }

        await context.SaveChangesAsync(ct);

        // Populate the DB-managed pgvector column now that new rows have DB-assigned ids (PostgreSQL only).
        await vectorWriter.WriteAsync(
            context,
            vectorWrites.Select(x => (x.Row.Id, x.Vector)).ToList(),
            fingerprint,
            ct);

        var withBlurb = blurbs.Count(x => x != null);
        logger.LogInformation(
            "Doc-chunk re-index for project {ProjectId}: {Chunks} chunk(s) ({New} new, {Blurbs} with contextual blurb), {Pruned} stale chunk(s) pruned.",
            projectId, desired.Count, newChunks.Count, withBlurb, staleChunks.Count);

        // Contextual retrieval enabled but EVERY chunk's blurb generation threw (not merely returned blank):
        // the raw chunks were still embedded (never dropped), but a total provider outage would otherwise be
        // invisible — an Information-level withBlurb==0 is indistinguishable from contextual retrieval being
        // off. Surface it as an Error so the failure is visible even though the job itself stays green.
        if (settings.EnableContextualRetrieval && blurbAttempts > 0 && blurbFailures == blurbAttempts)
        {
            logger.LogError(
                "Contextual retrieval enabled but blurb generation failed for all {Failed}/{Total} attempted chunk(s) of project {ProjectId} — embedded raw chunks; check the LLM provider.",
                blurbFailures, blurbAttempts, projectId);
        }
    }

    // Glossary pass (Tier-3 ⑪): embed each ACTIVE glossary term (masked term + synonyms, matching the
    // masked-question retrieval in GetSmartContextForAskAsync) and upsert its vector into McpEmbedding
    // (OwnerType=GlossaryTerm, OwnerId=term id, ProjectId set, DataSourceId unused). Vectors for terms that
    // no longer exist OR were deactivated are pruned. Its own unit of work (§5.7) with a single SaveChanges;
    // term ids are DB-assigned at create time (no two-phase save needed, unlike doc chunks).
    private async Task IndexGlossaryTermsAsync(int projectId, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var terms = await context.McpGlossaryTerms
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.IsActive)
            .Select(x =>
                new GlossaryTermSource
                {
                    Id = x.Id,
                    Term = x.Term,
                    Synonyms = x.Synonyms
                })
            .ToListAsync(ct);

        var existingEmbeddings = await context.McpEmbeddings
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.OwnerType == McpEmbeddingOwnerType.GlossaryTerm)
            .ToListAsync(ct);

        // Nothing to embed AND nothing to prune → no-op (no idle SaveChanges).
        if (terms.Count == 0 && existingEmbeddings.Count == 0)
        {
            return;
        }

        var activeIds = terms
            .Select(x => x.Id)
            .ToHashSet();

        // A vector an overlapping run inserted twice: keep the lowest id per term and remove the rest in this save.
        var duplicateEmbeddings = ExtraRows(existingEmbeddings, x => x.OwnerId);
        var duplicateEmbeddingIds = duplicateEmbeddings
            .Select(x => x.Id)
            .ToHashSet();

        var staleEmbeddings = existingEmbeddings
            .Where(x => !activeIds.Contains(x.OwnerId))
            .Where(x => !duplicateEmbeddingIds.Contains(x.Id))
            .ToList();

        var embeddingByOwnerId = existingEmbeddings
            .Where(x => activeIds.Contains(x.OwnerId))
            .Where(x => !duplicateEmbeddingIds.Contains(x.Id))
            .ToDictionary(x => x.OwnerId);

        var fingerprint = StoredModelFingerprint;
        var newEmbeddings = new List<McpEmbedding>();
        // (Row, vector) pairs to push into the DB-managed pgvector column after SaveChanges assigns ids.
        var vectorWrites = new List<(McpEmbedding Row, float[] Vector)>();
        if (terms.Count > 0)
        {
            var texts = terms
                .Select(x => EmbeddingMaskingHelper.Mask(x.Term + " " + (x.Synonyms ?? "")))
                .ToList();

            var vectors = await embeddingService.EmbedBatchAsync(texts, ct);
            var dimensions = embeddingService.Dimensions;
            await ClearOtherModelVectorsAsync(context, embeddingByOwnerId.Values, fingerprint, ct);

            for (var i = 0; i < terms.Count; i++)
            {
                var bytes = EmbeddingCodec.ToBytes(vectors[i]);
                if (embeddingByOwnerId.TryGetValue(terms[i].Id, out var row))
                {
                    row.EmbeddingBytes = bytes;
                    row.Model = EmbeddingModelName;
                    row.Dimensions = dimensions;
                    row.EmbeddingVersion = CurrentEmbeddingVersion;
                    row.ModelFingerprint = fingerprint;
                    vectorWrites.Add((row, vectors[i]));
                }
                else
                {
                    var newRow = new McpEmbedding
                    {
                        // Glossary embeddings are project-scoped; DataSourceId is unused (retrieval filters on project_id).
                        DataSourceId = null,
                        ProjectId = projectId,
                        OwnerType = McpEmbeddingOwnerType.GlossaryTerm,
                        OwnerId = terms[i].Id,
                        EmbeddingBytes = bytes,
                        Model = EmbeddingModelName,
                        Dimensions = dimensions,
                        EmbeddingVersion = CurrentEmbeddingVersion,
                        ModelFingerprint = fingerprint
                    };
                    newEmbeddings.Add(newRow);
                    vectorWrites.Add((newRow, vectors[i]));
                }
            }
        }

        if (newEmbeddings.Count > 0)
        {
            await context.McpEmbeddings.AddRangeAsync(newEmbeddings, ct);
        }

        if (staleEmbeddings.Count > 0)
        {
            context.McpEmbeddings.RemoveRange(staleEmbeddings);
        }

        if (duplicateEmbeddings.Count > 0)
        {
            context.McpEmbeddings.RemoveRange(duplicateEmbeddings);
        }

        await context.SaveChangesAsync(ct);

        LogDuplicatesRemoved(projectId, duplicateEmbeddings.Count);

        // Populate the DB-managed pgvector column now that new rows have DB-assigned ids (PostgreSQL only).
        await vectorWriter.WriteAsync(
            context,
            vectorWrites.Select(x => (x.Row.Id, x.Vector)).ToList(),
            fingerprint,
            ct);

        logger.LogInformation(
            "Glossary re-index for project {ProjectId}: {Terms} active term(s) embedded ({New} new), {Pruned} stale vector(s) pruned.",
            projectId, terms.Count, newEmbeddings.Count, staleEmbeddings.Count);
    }

    // The rows' vectors are written after the save that names the new model, so the old ones go first.
    private async Task ClearOtherModelVectorsAsync(BeaconContext context, IEnumerable<McpEmbedding> rows, string fingerprint, CancellationToken ct)
    {
        var otherModelIds = rows
            .Where(x => !CurrentEmbedding.IsCurrent(x, fingerprint))
            .Select(x => x.Id)
            .ToList();

        await vectorWriter.ClearAsync(context, otherModelIds, ct);
    }

    // The project-wide pass also removes vectors whose chunk is gone. A knowledge source's documents leave none
    // (SaveImportedVectorsAsync); a host document archived while this pass embeds its chunks can. Such a vector is never
    // served: search reads vectors of served chunks only.
    private async Task IndexImportedDocumentsAsync(int projectId, CancellationToken ct)
    {
        await RemoveOrphanedVectorsAsync(projectId, ct);
        await IndexImportedDocChunksAsync(projectId, null, ct);
        await RemoveOrphanedVectorsAsync(projectId, ct);
    }

    private async Task RemoveOrphanedVectorsAsync(int projectId, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var removed = await BuildOrphanedVectorsQuery(context, projectId)
            .ExecuteDeleteAsync(ct);
        if (removed > 0)
        {
            logger.LogInformation(
                "Doc-chunk re-index for project {ProjectId} removed {Removed} vector(s) whose chunk no longer exists.",
                projectId, removed);
        }
    }

    // Internal for translation tests. The project's document-chunk vectors whose chunk row is gone.
    internal static IQueryable<McpEmbedding> BuildOrphanedVectorsQuery(BeaconContext context, int projectId)
    {
        return context.McpEmbeddings
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.OwnerType == McpEmbeddingOwnerType.DocChunk)
            .Where(x => !context.McpDocChunks.Any(y => y.Id == x.OwnerId));
    }

    // Imported-document pass: embed "{title}\n\n{chunk}" (a knowledge source's chunk with its space and breadcrumb before
    // the title, ImportedEmbeddingText) for every imported chunk of the project whose vector is missing or was produced
    // by another model/version. The imported-document writer deletes a changed document's chunks and their vectors and
    // writes fresh chunk rows, so "missing" is exactly the changed documents. No contextual blurb: the document title
    // already situates the chunk. With document ids only those documents'
    // chunks and vectors are read (a write's own pass); without, the whole project's.
    private async Task IndexImportedDocChunksAsync(int projectId, IReadOnlyCollection<int>? documentIds, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var chunks = await BuildImportedChunksQuery(context, projectId, documentIds)
            .ToListAsync(ct);

        if (chunks.Count == 0)
        {
            return;
        }

        var chunkIds = chunks
            .Select(x => x.Id)
            .ToList();

        // The vectors themselves are not read: only which chunk has one, and from which model.
        var embeddings = await context.McpEmbeddings
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.OwnerType == McpEmbeddingOwnerType.DocChunk)
            .Where(x => chunkIds.Contains(x.OwnerId))
            .Select(x =>
                new
                {
                    x.Id,
                    x.OwnerId,
                    x.Model,
                    x.EmbeddingVersion,
                    x.ModelFingerprint
                })
            .ToListAsync(ct);

        // A vector an overlapping run inserted twice: the lowest id per chunk is kept and the rest are removed.
        var kept = embeddings
            .GroupBy(x => x.OwnerId)
            .Select(x => x.MinBy(y => y.Id)!)
            .ToDictionary(x => x.OwnerId);
        var duplicateIds = embeddings
            .Where(x => kept[x.OwnerId].Id != x.Id)
            .Select(x => x.Id)
            .ToList();
        if (duplicateIds.Count > 0)
        {
            await context.McpEmbeddings
                .Where(x => duplicateIds.Contains(x.Id))
                .ExecuteDeleteAsync(ct);
            LogDuplicatesRemoved(projectId, duplicateIds.Count);
        }

        var fingerprint = StoredModelFingerprint;
        var pending = chunks
            .Where(x => !kept.TryGetValue(x.Id, out var row) || !CurrentEmbedding.IsCurrent(row.Model, row.EmbeddingVersion, row.ModelFingerprint, fingerprint))
            .ToList();
        if (pending.Count == 0)
        {
            return;
        }

        // Embedded before any row is locked: a delete waits for a save below, never for the model.
        var vectors = await embeddingService.EmbedBatchAsync(EmbeddingTextsOf(projectId, pending), ct);
        await SaveVectorsAsync(projectId, pending.Select((x, i) => (x, vectors[i])).ToList(), pending.Count, ct);
    }

    private List<string> EmbeddingTextsOf(int projectId, List<ImportedChunkSource> pending)
    {
        var unreadablePlaces = 0;
        var texts = new List<string>(pending.Count);
        foreach (var chunk in pending)
        {
            var place = chunk.KnowledgeSourceId == null ? null : KnowledgeSourcePagePlace.Read(chunk.FrontmatterJson);
            if (chunk.KnowledgeSourceId != null && place == null)
            {
                unreadablePlaces++;
            }

            texts.Add(ImportedEmbeddingText(chunk, place));
        }

        if (unreadablePlaces > 0)
        {
            logger.LogWarning(
                "Imported-document chunk embedding for project {ProjectId}: the stored frontmatter of {Unreadable} knowledge-source chunk(s) could not be read; they were embedded with their title only.",
                projectId, unreadablePlaces);
        }

        return texts;
    }

    private async Task SaveVectorsAsync(int projectId, List<(ImportedChunkSource Chunk, float[] Vector)> embedded, int pending, CancellationToken ct)
    {
        var saved = 0;
        var bySource = embedded
            .Select(x =>
                new
                {
                    x.Chunk.KnowledgeSourceId,
                    Vector = new ImportedChunkVector(x.Chunk.Id, x.Vector)
                })
            .GroupBy(x => x.KnowledgeSourceId, x => x.Vector);
        foreach (var source in bySource)
        {
            foreach (var batch in source.Chunk(VectorSaveBatchSize))
            {
                saved += await SaveImportedVectorsAsync(projectId, source.Key, batch, ct);
            }
        }

        logger.LogInformation(
            "Imported-document chunk embedding for project {ProjectId}: {Saved} of {Pending} pending vector(s) saved.",
            projectId, saved, pending);
    }

    // Saves vectors only for chunks that still exist. A knowledge source's row is taken first, in the save's own
    // transaction, as every write, delete and removal of its documents takes it (KnowledgeSourceRemoval): a delete that
    // committed before leaves no chunk to save a vector for, and one that comes later waits and then finds the vector. A
    // host document has no such row; what a race leaves there is removed by the project-wide pass (RemoveOrphanedVectorsAsync).
    // The transaction also keeps a row and its pgvector column together: a row without its vector would count as current.
    private async Task<int> SaveImportedVectorsAsync(int projectId, int? knowledgeSourceId, IReadOnlyList<ImportedChunkVector> vectors, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var saved = 0;
        var strategy = context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            saved = 0;
            await using var transaction = await context.Database.BeginTransactionAsync(ct);
            if (knowledgeSourceId != null && await KnowledgeSourceRemoval.TakeLiveAsync(context, [knowledgeSourceId.Value], projectId, ct) == 0)
            {
                return;
            }

            saved = await SaveVectorsOfLiveChunksAsync(context, projectId, vectors, ct);
            await transaction.CommitAsync(ct);
        });

        return saved;
    }

    private async Task<int> SaveVectorsOfLiveChunksAsync(BeaconContext context, int projectId, IReadOnlyList<ImportedChunkVector> vectors, CancellationToken ct)
    {
        var chunkIds = vectors
            .Select(x => x.ChunkId)
            .ToList();
        var liveIds = (await context.McpDocChunks
            .Where(x => x.ProjectId == projectId)
            .Where(x => chunkIds.Contains(x.Id))
            .Select(x => x.Id)
            .ToListAsync(ct))
            .ToHashSet();
        var rows = (await context.McpEmbeddings
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.OwnerType == McpEmbeddingOwnerType.DocChunk)
            .Where(x => chunkIds.Contains(x.OwnerId))
            .ToListAsync(ct))
            .GroupBy(x => x.OwnerId)
            .ToDictionary(x => x.Key, x => x.MinBy(y => y.Id)!);

        var fingerprint = StoredModelFingerprint;
        var added = new List<McpEmbedding>();
        var writes = new List<(McpEmbedding Row, float[] Vector)>();
        foreach (var vector in vectors.Where(x => liveIds.Contains(x.ChunkId)))
        {
            var bytes = EmbeddingCodec.ToBytes(vector.Vector);
            if (rows.TryGetValue(vector.ChunkId, out var row))
            {
                row.EmbeddingBytes = bytes;
                row.Model = EmbeddingModelName;
                row.Dimensions = embeddingService.Dimensions;
                row.EmbeddingVersion = CurrentEmbeddingVersion;
                row.ModelFingerprint = fingerprint;
            }
            else
            {
                row = new McpEmbedding
                {
                    DataSourceId = null,
                    ProjectId = projectId,
                    OwnerType = McpEmbeddingOwnerType.DocChunk,
                    OwnerId = vector.ChunkId,
                    EmbeddingBytes = bytes,
                    Model = EmbeddingModelName,
                    Dimensions = embeddingService.Dimensions,
                    EmbeddingVersion = CurrentEmbeddingVersion,
                    ModelFingerprint = fingerprint
                };
                added.Add(row);
            }

            writes.Add((row, vector.Vector));
        }

        if (writes.Count == 0)
        {
            return 0;
        }

        await context.McpEmbeddings.AddRangeAsync(added, ct);
        await context.SaveChangesAsync(ct);

        // Populate the DB-managed pgvector column now that new rows have DB-assigned ids (PostgreSQL only).
        await vectorWriter.WriteAsync(
            context,
            writes.Select(x => (x.Row.Id, x.Vector)).ToList(),
            fingerprint,
            ct);

        return writes.Count;
    }

    // Internal for translation tests (InternalsVisibleTo Beacon.Tests). The frontmatter is loaded for a knowledge source's
    // document only: a host document's is never part of its embedded text.
    internal static IQueryable<ImportedChunkSource> BuildImportedChunksQuery(BeaconContext context, int projectId, IReadOnlyCollection<int>? documentIds = null)
    {
        var chunks = context.McpDocChunks
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.ImportedDocumentId != null);
        if (documentIds != null)
        {
            chunks = chunks.Where(x => documentIds.Contains(x.ImportedDocumentId!.Value));
        }

        return SourcesOf(chunks);
    }

    // Internal for translation tests. The next portion of the project's imported chunks without a current vector.
    internal static IQueryable<ImportedChunkSource> BuildPendingChunksQuery(BeaconContext context, int projectId, int afterChunkId, string modelFingerprint)
    {
        var chunks = ImportedDocumentIndexing.PendingChunksQuery(context, projectId, modelFingerprint)
            .Where(x => x.Id > afterChunkId)
            .OrderBy(x => x.Id)
            .Take(PendingBatchSize);

        return SourcesOf(chunks);
    }

    private static IQueryable<ImportedChunkSource> SourcesOf(IQueryable<McpDocChunk> chunks)
    {
        return chunks
            .OrderBy(x => x.Id)
            .Select(x =>
                new ImportedChunkSource(
                    x.Id,
                    x.ImportedDocument!.Title,
                    x.ChunkText,
                    x.ImportedDocument.KnowledgeSourceId,
                    x.ImportedDocument.KnowledgeSourceId != null ? x.ImportedDocument.FrontmatterJson : null));
    }

    /// <summary>
    /// The text embedded for an imported chunk: a host document's is "{title}\n\n{chunk}", as it always was; a knowledge
    /// source's is "{space} › {breadcrumb …} › {title}\n\n{chunk}", read from <paramref name="place"/> (missing parts left
    /// out, the title only when the frontmatter was unreadable). Each part is external text kept on one line, so the
    /// prefix stays one line. The stored chunk text is not changed.
    /// </summary>
    internal static string ImportedEmbeddingText(ImportedChunkSource chunk, KnowledgeSourcePagePlace? place)
    {
        if (chunk.KnowledgeSourceId == null)
        {
            return BuildEmbeddingText(chunk.Title, chunk.ChunkText);
        }

        var parts = new List<string?> { place?.SpaceKey };
        parts.AddRange(place?.Breadcrumb ?? []);
        parts.Add(chunk.Title);

        var prefix = string.Join(
            " › ",
            parts
                .Select(x => PromptData.OneLine(x).Trim())
                .Where(x => x.Length > 0));

        return BuildEmbeddingText(prefix, chunk.ChunkText);
    }

    // The rows past the first (lowest id) of each key: what an overlapping run inserted a second time.
    private static List<T> ExtraRows<T, TKey>(IEnumerable<T> rows, Func<T, TKey> keyOf)
        where T : BaseEntity
    {
        return rows
            .GroupBy(keyOf)
            .SelectMany(x => x
                .OrderBy(y => y.Id)
                .Skip(1))
            .ToList();
    }

    private void LogDuplicatesRemoved(int projectId, int removed)
    {
        if (removed == 0)
        {
            return;
        }

        logger.LogWarning(
            "Doc-chunk re-index for project {ProjectId} removed {Removed} duplicate chunk or vector row(s) an overlapping run had written.",
            projectId, removed);
    }

    private async Task<BlurbResult> GenerateBlurbAsync(ILlmProvider provider, int sectionId, string sectionText, string chunkText, CancellationToken ct)
    {
        try
        {
            var request = new LlmRequest
            {
                SystemPrompt = BlurbSystemPrompt,
                Messages = [new ChatMessage(ConversationRole.User, BuildBlurbUserMessage(sectionText, chunkText))],
                Temperature = 0.0m,
                MaxTokens = BlurbMaxTokens,
                Priority = LlmRequestPriority.Background,
                Operation = LlmOperations.DocIndexing
            };

            var response = await provider.CompleteAsync(request, ct);
            var blurb = response.Content?.Trim();
            // Legitimately-blank response is NOT a failure — the raw chunk is embedded and the provider is fine.
            return new BlurbResult(string.IsNullOrWhiteSpace(blurb) ? null : blurb, Failed: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Best-effort: a provider outage / not-configured error must never drop the chunk. Embed the raw
            // chunk (null blurb) and flag the FAILURE so an all-failed project can be surfaced as an Error
            // (§ Unwanted behaviours — blurb failure → raw chunk).
            logger.LogWarning("Contextual blurb generation failed for a doc chunk of section {SectionId}; embedding raw chunk ({Failure}).", sectionId, FailureCodes.Describe(ex));
            return new BlurbResult(null, Failed: true);
        }
    }

    private static string BuildBlurbUserMessage(string sectionText, string chunkText) =>
        $"""
        {PromptData.Fence("document", sectionText)}

        Here is the chunk we want to situate within the document:
        {PromptData.Fence("chunk", chunkText)}

        Give a short succinct context to situate this chunk within the section for retrieval. Answer only with the succinct context and nothing else.
        """;

    // The blurb is prepended to the chunk before embedding so the vector carries the situating context
    // (Anthropic contextual retrieval). Blank/absent blurb → embed the raw chunk unchanged.
    private static string BuildEmbeddingText(string? blurb, string chunkText) =>
        string.IsNullOrWhiteSpace(blurb) ? chunkText : blurb + "\n\n" + chunkText;

    private sealed class SectionSource
    {
        public int Id { get; init; }
        public string Content { get; init; } = null!;
        public ProjectDocSectionType SectionType { get; init; }
    }

    private sealed class GlossaryTermSource
    {
        public int Id { get; init; }
        public string Term { get; init; } = null!;
        public string? Synonyms { get; init; }
    }

    // KnowledgeSourceId is null for a host-shipped document; FrontmatterJson is loaded for a knowledge source's only.
    internal sealed record ImportedChunkSource(int Id, string Title, string ChunkText, int? KnowledgeSourceId = null, string? FrontmatterJson = null);

    private readonly record struct DesiredChunk(int SourceSectionId, int Index, string Text);

    // Distinguishes a blurb that THREW (Failed=true — provider error, raw chunk embedded) from one that
    // legitimately returned blank (Failed=false, Blurb=null), so an all-failed project is surfaced as Error.
    private readonly record struct BlurbResult(string? Blurb, bool Failed);

    // One step of a pending pass: how many chunks it read, the last one's id, and how many of them got no vector.
    private readonly record struct PendingPortion(int Read, int LastChunkId, int Failed);

    private sealed record ImportedChunkVector(int ChunkId, float[] Vector);
}
