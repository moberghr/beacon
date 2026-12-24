using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// Deletes a waiting file no task will read any more: its process stopped before the task was recorded, or the task was
/// given up before it ran. Run when an upload's state or the source's documents are read, so it does not depend on the
/// nightly job; a task that runs, or is refused before it does, deletes its own file.
/// </summary>
internal static class WaitingUploadCleanup
{
    /// <summary>How long a waiting file without a queued or running task is left alone: its start may still be on its way.</summary>
    internal static readonly TimeSpan OrphanedAfter = TimeSpan.FromMinutes(5);

    public static async Task RunAsync(
        IDbContextFactory<BeaconContext> contextFactory,
        IBackgroundTaskService backgroundTasks,
        int knowledgeSourceId,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var orphanedBefore = timeProvider.GetUtcNow().UtcDateTime - OrphanedAfter;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var old = context.ProjectDocumentUploads
            .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
            .Where(x => x.CreatedTime < orphanedBefore);
        if (!await old.AnyAsync(cancellationToken)
            || await backgroundTasks.IsActiveAsync(BackgroundTaskKind.DocumentUpload, knowledgeSourceId, cancellationToken))
        {
            return;
        }

        await old.ExecuteDeleteAsync(cancellationToken);
    }
}
