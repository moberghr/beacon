using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.Services;
using Beacon.Core.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Beacon.Core.HostDocs;

/// <summary>
/// Embeds what the writes of a project's imported documents left pending. The host's job for
/// <see cref="IBeaconScheduler.EnqueueDocumentIndexing"/> calls it, in a scope marked as system work.
/// </summary>
public interface IImportedDocumentIndexer
{
    Task RunAsync(int projectId, CancellationToken cancellationToken);
}

/// <summary>
/// The project's mark is cleared before anything is read. A write commits its documents first and looks at the mark after:
/// the documents of one that still finds it are read by this run, and one that no longer does hands over the next.
/// </summary>
internal sealed class ImportedDocumentIndexer(
    IDbContextFactory<BeaconContext> contextFactory,
    IDocChunkIndexingService? docChunkIndexing = null) : IImportedDocumentIndexer
{
    public async Task RunAsync(int projectId, CancellationToken cancellationToken)
    {
        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            await ImportedDocumentIndexing.ClearQueuedAsync(context, projectId, cancellationToken);
        }

        if (docChunkIndexing != null)
        {
            await docChunkIndexing.IndexPendingImportedDocumentsAsync(projectId, cancellationToken);
        }
    }
}

/// <summary>What became of the embedding of the documents a write saved.</summary>
/// <param name="Failed">It was tried in the request and did not complete.</param>
/// <param name="Pending">The documents have no embeddings yet.</param>
internal readonly record struct DocumentIndexingOutcome(bool Failed, bool Pending);

/// <summary>
/// Hands the embedding of written documents to one background job per project, and tells which documents still wait for it.
/// The state is never stored: a document is pending while one of its chunks has no current vector. A rewrite replaces the
/// chunks and drops their vectors in its own save, so a vector never stands for text that is gone.
/// </summary>
internal static class ImportedDocumentIndexing
{
    /// <summary>A job handed over this long ago that has not started may be lost: the next write hands over another.</summary>
    internal static readonly TimeSpan LostAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Runs after the write committed, so nothing here fails it, and a job is handed over whether the caller still waits or
    /// not. Without a scheduler that runs the job, or when the hand-over fails, the documents are embedded in the request.
    /// </summary>
    public static async Task<DocumentIndexingOutcome> AfterWriteAsync(
        IDbContextFactory<BeaconContext> contextFactory,
        IDocChunkIndexingService? indexing,
        IBeaconScheduler? scheduler,
        int projectId,
        IReadOnlyCollection<int> documentIds,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (indexing == null || documentIds.Count == 0)
        {
            return default;
        }

        if (scheduler?.IndexesDocumentsInBackground != true)
        {
            return InRequest(await DocChunkReindex.AfterImportAsync(indexing, projectId, documentIds, logger, cancellationToken));
        }

        try
        {
            if (!await indexing.IndexesProjectAsync(projectId, CancellationToken.None))
            {
                return default;
            }

            if (await HandOverAsync(contextFactory, scheduler, projectId))
            {
                return new DocumentIndexingOutcome(Failed: false, Pending: true);
            }

            logger.LogWarning("The host queued no job to index the documents of project {ProjectId}; they are indexed in the request.", projectId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Indexing the documents of project {ProjectId} could not be handed to the job runner; they are indexed in the request ({Failure}).",
                projectId,
                FailureCodes.Describe(ex));
        }

        return InRequest(await DocChunkReindex.PendingAsync(indexing, projectId, logger, cancellationToken));
    }

    /// <summary>The imported chunks of a project without a vector of the running model and the current version.</summary>
    public static IQueryable<McpDocChunk> PendingChunksQuery(BeaconContext context, int projectId, string modelFingerprint)
    {
        // A chunk's vector carries no data source: naming that lets the lookup use the unique owner index.
        var embeddings = context.McpEmbeddings
            .Where(x => x.DataSourceId == null)
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.OwnerType == McpEmbeddingOwnerType.DocChunk)
            .WhereCurrent(modelFingerprint);

        return context.McpDocChunks
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.ImportedDocumentId != null)
            .Where(x => !embeddings.Any(y => y.OwnerId == x.Id));
    }

    /// <summary>The ids of a project's pending imported documents, or only <paramref name="documentId"/> when it is one.</summary>
    public static IQueryable<int> PendingDocumentIdsQuery(BeaconContext context, int projectId, int? documentId, string modelFingerprint)
    {
        var chunks = PendingChunksQuery(context, projectId, modelFingerprint);
        if (documentId != null)
        {
            chunks = chunks.Where(x => x.ImportedDocumentId == documentId);
        }

        return chunks
            .Select(x => x.ImportedDocumentId!.Value)
            .Distinct();
    }

    /// <summary>The states of a project's imported documents, or of <paramref name="documentId"/> alone.</summary>
    public static async Task<DocumentIndexingStates> StatesAsync(
        BeaconContext context,
        IDocChunkIndexingService? indexing,
        int projectId,
        int? documentId,
        CancellationToken cancellationToken)
    {
        if (indexing == null || !await indexing.IndexesProjectAsync(projectId, cancellationToken))
        {
            return new DocumentIndexingStates(null);
        }

        var pending = await PendingDocumentIdsQuery(context, projectId, documentId, indexing.StoredModelFingerprint)
            .ToListAsync(cancellationToken);

        return new DocumentIndexingStates(pending.ToHashSet());
    }

    public static async Task<bool> IsPendingAsync(
        IDbContextFactory<BeaconContext> contextFactory,
        IDocChunkIndexingService? indexing,
        int projectId,
        int documentId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var states = await StatesAsync(context, indexing, projectId, documentId, cancellationToken);

        return states.Of(documentId) == DocumentIndexingState.Pending;
    }

    public static Task<int> ClearQueuedAsync(BeaconContext context, int projectId, CancellationToken cancellationToken)
    {
        return context.Projects
            .IgnoreQueryFilters()
            .Where(x => x.Id == projectId)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.DocumentIndexingQueuedTime, (DateTime?)null), cancellationToken);
    }

    private static DocumentIndexingOutcome InRequest(bool completed)
    {
        return new DocumentIndexingOutcome(Failed: !completed, Pending: !completed);
    }

    // True when a job will read the documents: this write's, or one that waits and has not started (it clears the mark
    // before it reads). The write that sets the mark hands the job over; when it cannot, it takes the mark back.
    private static async Task<bool> HandOverAsync(IDbContextFactory<BeaconContext> contextFactory, IBeaconScheduler scheduler, int projectId)
    {
        await using var context = await contextFactory.CreateDbContextAsync(CancellationToken.None);
        DateTime? now = DateTime.UtcNow;
        var lostBefore = now - LostAfter;
        var marked = await context.Projects
            .IgnoreQueryFilters()
            .Where(x => x.Id == projectId)
            .Where(x => x.DocumentIndexingQueuedTime == null || x.DocumentIndexingQueuedTime < lostBefore)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.DocumentIndexingQueuedTime, now), CancellationToken.None);
        if (marked == 0)
        {
            return true;
        }

        string? jobId = null;
        try
        {
            jobId = await scheduler.EnqueueDocumentIndexing(projectId);
        }
        finally
        {
            if (jobId == null)
            {
                await ClearQueuedAsync(context, projectId, CancellationToken.None);
            }
        }

        return jobId != null;
    }
}

/// <summary>Which documents are pending; null when the project's documents are not embedded at all.</summary>
internal sealed class DocumentIndexingStates(HashSet<int>? pending)
{
    public DocumentIndexingState Of(int documentId)
    {
        if (pending == null)
        {
            return DocumentIndexingState.KeywordOnly;
        }

        return pending.Contains(documentId) ? DocumentIndexingState.Pending : DocumentIndexingState.Indexed;
    }
}
