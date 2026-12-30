using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// Deletes a waiting file no task will read any more: its process stopped before the task was recorded, or the task has
/// ended without it. Run when an upload's state or the source's documents are read, so it does not depend on the
/// nightly job; a task that runs, or is refused before it does, deletes its own file.
/// </summary>
internal static class WaitingUploadCleanup
{
    /// <summary>How long a waiting file is left alone: its start may still be on its way.</summary>
    internal static readonly TimeSpan OrphanedAfter = TimeSpan.FromMinutes(5);

    public static async Task RunAsync(
        IDbContextFactory<BeaconContext> contextFactory,
        IBackgroundTaskService backgroundTasks,
        int knowledgeSourceId,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var waits = await context.ProjectDocumentUploads
            .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
            .AnyAsync(cancellationToken);
        if (!waits)
        {
            return;
        }

        // Asked for what it does: a task that stopped long ago is given up, so its file counts as left.
        await backgroundTasks.IsActiveAsync(BackgroundTaskKind.DocumentUpload, knowledgeSourceId, cancellationToken);
        await OrphansOf(context, knowledgeSourceId, timeProvider).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// The source's files older than <see cref="OrphanedAfter"/> that have no task, or one that has ended. Safe to delete in
    /// one statement while an upload records its task: that takes the file's row, and a delete that waited for it judges the
    /// row again with its new task, but reads the tasks as they were when it began. So the task must be seen to have ended;
    /// "no unfinished task" would hold for one recorded meanwhile.
    /// </summary>
    internal static IQueryable<ProjectDocumentUpload> OrphansOf(BeaconContext context, int knowledgeSourceId, TimeProvider timeProvider)
    {
        var orphanedBefore = timeProvider.GetUtcNow().UtcDateTime - OrphanedAfter;
        var ended = context.BackgroundTasks
            .Where(x => x.State != BackgroundTaskState.Queued)
            .Where(x => x.State != BackgroundTaskState.Running);

        return context.ProjectDocumentUploads
            .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
            .Where(x => x.CreatedTime < orphanedBefore)
            .Where(x => x.TaskId == null || ended.Any(y => y.Id == x.TaskId));
    }
}
