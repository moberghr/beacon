using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources.Websites;
using Beacon.Core.SecurityAudit;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.KnowledgeSources;

/// <summary>
/// Runs a <see cref="BackgroundTaskKind.KnowledgeSourceSync"/> task: one sync of a Confluence or website source (the subject), as the user
/// who started it. Before anything reaches the site it checks again that the user may still manage the source's project
/// (<see cref="ProjectAction.Manage"/>: curating is interactive only and is checked when the sync is requested) and still holds <see cref="BeaconPermissions.DataSourceAdmin"/> (or is
/// an Admin; <see cref="BackgroundTaskRequesterPermissions"/>), and skips the task
/// (<see cref="BackgroundTaskFailureCodes.Forbidden"/>) when not; a source that is gone or archived skips it as
/// <see cref="BackgroundTaskFailureCodes.NotFound"/>, a disabled source or the deployment lock off with the sync's own code,
/// and a task given up as abandoned meanwhile as <see cref="BackgroundTaskFailureCodes.Abandoned"/>. The sync is bounded by
/// <see cref="SyncTimeout"/>: running past it fails the task with <see cref="KnowledgeSourceSyncCodes.SyncTimeout"/>, the
/// caller's cancellation with <see cref="BackgroundTaskFailureCodes.Cancelled"/>, a site failure with its
/// <c>site_*</c> or <c>host_not_allowed</c> code (<see cref="BackgroundTaskFailureCodes.Of"/>). Stored credentials that
/// cannot be read fail the task (<see cref="KnowledgeSourceSyncCodes.CredentialsUnreadable"/>), and a changed-pages listing
/// that stopped where the cursor cannot move past it with <see cref="KnowledgeSourceSyncCodes.ListingStalled"/>. A sync that
/// ran succeeds with its <see cref="KnowledgeSourceSyncResult.WarningCount"/> (at least one for a partial run). It is on
/// record when it ends (<c>knowledge_sources.source_synced</c>: its result code — <c>synced</c>, <c>synced_partial</c> or
/// <c>listing_stalled</c> — the documents it added, updated, left unchanged and removed, the pages it left out as
/// restricted, excluded by robots.txt, unverified or oversized, kept as plain text or re-imported, how its listing and full pass ended and why,
/// whether its cursor moved and whether the embedding re-index after its write did not complete; a failed one with the
/// failure code only), and a skipped task as
/// <c>knowledge_sources.sync_skipped</c> with the reason's code: ids, counts and codes only.
/// </summary>
internal sealed class KnowledgeSourceSyncTaskExecutor(
    IKnowledgeSourceSyncService syncService,
    IWebsiteSyncService websiteSyncService,
    IProjectAccessEvaluator projectAccess,
    BackgroundTaskRequesterPermissions permissions,
    IBackgroundTaskHeartbeat heartbeat,
    IDbContextFactory<BeaconContext> contextFactory,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider) : IBackgroundTaskExecutor
{
    /// <summary>The longest one sync may run before it is cancelled.</summary>
    internal static readonly TimeSpan SyncTimeout = TimeSpan.FromHours(1);

    /// <summary>The time past <see cref="SyncTimeout"/> after which a silent task is given up.</summary>
    internal static readonly TimeSpan AbandonMargin = TimeSpan.FromMinutes(15);

    public BackgroundTaskKind Kind => BackgroundTaskKind.KnowledgeSourceSync;

    public TimeSpan AbandonAfter => SyncTimeout + AbandonMargin;

    public async Task<BackgroundTaskOutcome> ExecuteAsync(BackgroundTaskContext task, CancellationToken cancellationToken)
    {
        // Archived sources included: the project check runs first, and the sync answers that the source is archived.
        SyncedSource? source;
        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            source = await context.ProjectKnowledgeSources
                .IgnoreQueryFilters()
                .Where(x => x.Id == task.SubjectId)
                .Select(x => new SyncedSource(x.ProjectId, x.Type))
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (source == null)
        {
            return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.NotFound);
        }

        // Curate is an interactive action (checked when the sync is requested); a job's run-as scope never carries it, so the
        // job checks Manage, the strongest action that scope can hold.
        var scope = await projectAccess.GetScopeAsync(cancellationToken);
        if (!scope.Allows(source.ProjectId, ProjectAction.Manage))
        {
            return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.Forbidden);
        }

        if (!await permissions.HoldsAsync(BeaconPermissions.DataSourceAdmin, task.TaskId, cancellationToken))
        {
            return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.Forbidden);
        }

        if (!await heartbeat.BeatAsync(task.TaskId, cancellationToken))
        {
            return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.Abandoned);
        }

        using var timeout = new CancellationTokenSource(SyncTimeout, timeProvider);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        KnowledgeSourceSyncResult result;
        try
        {
            result = source.Type == KnowledgeSourceType.Website
                ? await websiteSyncService.SyncAsync(task.SubjectId, bounded.Token)
                : await syncService.SyncAsync(task.SubjectId, bounded.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Its own time ran out, not the caller's cancellation: the task fails with its own code.
            await securityAudit.RecordAsync(SyncedEvent(task, source.ProjectId, KnowledgeSourceSyncCodes.SyncTimeout, null), CancellationToken.None);

            throw new BackgroundTaskFailedException(KnowledgeSourceSyncCodes.SyncTimeout);
        }
        catch (Exception ex)
        {
            // The sync ran and failed (a listing or write that threw, or the caller cancelled it): on record with the task's
            // failure code, and the task fails with it.
            await securityAudit.RecordAsync(SyncedEvent(task, source.ProjectId, BackgroundTaskFailureCodes.Of(ex), null), CancellationToken.None);
            throw;
        }

        switch (result.Code)
        {
            case KnowledgeSourceSyncCodes.Synced:
                await securityAudit.RecordAsync(SyncedEvent(task, source.ProjectId, result.ResultCode, result), CancellationToken.None);

                return new BackgroundTaskOutcome(result.WarningCount);
            case KnowledgeSourceSyncCodes.ListingStalled:
                // It wrote what it read, but its cursor cannot move past it: the next sync would read the same pages again.
                await securityAudit.RecordAsync(SyncedEvent(task, source.ProjectId, result.ResultCode, result), CancellationToken.None);

                throw new BackgroundTaskFailedException(KnowledgeSourceSyncCodes.ListingStalled);
            case KnowledgeSourceSyncCodes.CredentialsUnreadable:
                await securityAudit.RecordAsync(SyncedEvent(task, source.ProjectId, result.Code, null), CancellationToken.None);

                throw new BackgroundTaskFailedException(KnowledgeSourceSyncCodes.CredentialsUnreadable);
            case KnowledgeSourceSyncCodes.NotFound or KnowledgeSourceSyncCodes.Archived:
                return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.NotFound);
            default:
                return BackgroundTaskOutcome.Skipped(result.Code);
        }
    }

    /// <summary>A sync the task refused or that read nothing, on record with the task and the reason's code.</summary>
    public SecurityAuditEntry? SkippedEvent(BackgroundTaskContext task, string code)
        => new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceSyncSkipped)
            .On(SecurityAuditResources.KnowledgeSource, task.SubjectId)
            .Ending(SecurityAuditOutcomes.Refused)
            .With(new SecurityAuditDetails()
                .Add("taskId", task.TaskId)
                .AddCode("reason", code));

    // A sync that ran: a success (synced or synced_partial) or a stalled listing with what it wrote, skipped and how far it
    // got, or a failure (no counts) with its code.
    private static SecurityAuditEntry SyncedEvent(BackgroundTaskContext task, int projectId, string code, KnowledgeSourceSyncResult? result)
        => new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceSynced)
            .On(SecurityAuditResources.KnowledgeSource, task.SubjectId)
            .InProject(projectId)
            .Ending(result?.IsSynced == true ? SecurityAuditOutcomes.Success : SecurityAuditOutcomes.Failure)
            .With(new SecurityAuditDetails()
                .Add("taskId", task.TaskId)
                .AddCode("result", code)
                .Add("added", result?.Added)
                .Add("updated", result?.Updated)
                .Add("unchanged", result?.Unchanged)
                .Add("removed", result?.Removed)
                .Add("skippedRestricted", result?.RestrictedPages)
                .Add("excludedByRobots", result?.WebsiteStop == null ? null : result.ExcludedByRobotsPages)
                .Add("unverified", result?.UnverifiedPages)
                .Add("oversized", result?.OversizedPages)
                .Add("overChunkLimit", result?.OverChunkLimitPages)
                .Add("plainFallback", result?.PlainTextPages)
                .Add("reimported", result?.ReimportedPages)
                .Add("listingComplete", result?.ListingComplete)
                .AddCode("listingStop", result?.ListingStopCode)
                .AddCode("fullPass", result == null ? null : KnowledgeSourceFullPasses.CodeOf(result.FullPass))
                .AddCode("fullPassReason", result?.FullPassReason)
                .AddCode("reimportStop", result?.ReimportStop is { } stop ? ConfluenceListingStops.CodeOf(stop) : null)
                .Add("cursorMoved", result?.CursorMoved)
                .AddCode("cursorCode", result?.CursorCode)
                .Add("reindexFailed", result?.ReindexFailed));

    private sealed record SyncedSource(int ProjectId, KnowledgeSourceType Type);
}
