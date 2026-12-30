using Microsoft.Extensions.Logging;
using Beacon.Core.Helpers;

namespace Beacon.Core.Services;

/// <summary>
/// Indexes a project's glossary terms and documentation chunks right after a write that changed them committed (a glossary
/// term created or edited, a documentation generation finished), so retrieval does not wait for the recurring re-index.
/// Best effort: a failure is logged as a Warning with the project id and failure code only (never the exception or any
/// content) and the recurring re-index catches up; the write is never failed or rolled back by it. A cancellation by the
/// caller (the write already committed) is logged as Information. A host without
/// Beacon.AI registers no indexer, and nothing is indexed. Returns false when the re-index did not complete (failed or
/// cancelled), true otherwise (also when there is no indexer).
/// </summary>
public static class DocChunkReindex
{
    public static Task<bool> AfterWriteAsync(
        IDocChunkIndexingService? indexing,
        int projectId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        return RunAsync(indexing, x => x.ReindexProjectAsync(projectId, cancellationToken), projectId, logger, cancellationToken);
    }

    /// <summary>As <see cref="AfterWriteAsync"/>, after a write that added or rewrote these imported documents: only their chunks are read and embedded.</summary>
    public static Task<bool> AfterImportAsync(
        IDocChunkIndexingService? indexing,
        int projectId,
        IReadOnlyCollection<int> documentIds,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        return documentIds.Count == 0
            ? Task.FromResult(true)
            : RunAsync(indexing, x => x.ReindexImportedDocumentsAsync(projectId, documentIds, cancellationToken), projectId, logger, cancellationToken);
    }

    /// <summary>As <see cref="AfterWriteAsync"/>, for everything pending in the project: other writes may have left theirs to a job that was not handed over.</summary>
    internal static Task<bool> PendingAsync(
        IDocChunkIndexingService indexing,
        int projectId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        return RunAsync(indexing, x => x.IndexPendingImportedDocumentsAsync(projectId, cancellationToken), projectId, logger, cancellationToken);
    }

    private static async Task<bool> RunAsync(
        IDocChunkIndexingService? indexing,
        Func<IDocChunkIndexingService, Task> reindex,
        int projectId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (indexing == null)
        {
            return true;
        }

        try
        {
            await reindex(indexing);

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller went away after its write committed: nothing failed, the recurring re-index catches up.
            logger.LogInformation(
                "Indexing the glossary and documentation chunks of project {ProjectId} after a write was cancelled; the recurring re-index catches up.",
                projectId);

            return false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Indexing the glossary and documentation chunks of project {ProjectId} after a write failed; the recurring re-index catches up ({Failure}).",
                projectId,
                FailureCodes.Describe(ex));

            return false;
        }
    }
}
