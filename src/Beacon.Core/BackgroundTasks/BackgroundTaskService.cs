using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Beacon.Core.BackgroundTasks;

/// <summary>
/// <see cref="IBackgroundTaskService"/> over the <c>BackgroundTasks</c> table. Each step of a task's life (queued, handed
/// over, running, finished) is its own short write, outside the unit of work of whoever calls it: the job runs elsewhere
/// and later, so its state cannot commit with the request. A step writes only from the state it expects (queued to running,
/// running to finished), so a task given up as abandoned is never written back as running; one given up while its work
/// still ran records that work's own outcome when it ends. Off a request, the
/// run acts as the user who started the task (<see cref="IRunAsScope"/>, checked to resolve to the same <c>Users.Id</c>), never
/// as the system; a task started by a caller
/// without a stored user (a host without Beacon user management, where such an owner runs as the system anyway) keeps the
/// job's system scope.
/// </summary>
internal sealed class BackgroundTaskService(
    IDbContextFactory<BeaconContext> contextFactory,
    IEnumerable<IBackgroundTaskExecutor> executors,
    IBeaconScheduler scheduler,
    IBeaconActorAccessor actorAccessor,
    IBeaconRequestPrincipal requestPrincipal,
    IRunAsScope runAs,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    ILogger<BackgroundTaskService> logger) : IBackgroundTaskService
{
    /// <summary>
    /// A queued task the job runner never got (the process stopped between recording it and handing it over, or the
    /// hand-over's job id was never written) is given up this long after it was recorded, not after its kind's limit: the
    /// hand-over takes milliseconds.
    /// </summary>
    internal static readonly TimeSpan LostAfter = TimeSpan.FromMinutes(5);

    public Task<BackgroundTaskTicket?> StartAsync(
        BackgroundTaskKind kind,
        int subjectId,
        Func<int, SecurityAuditEntry>? auditEvent,
        CancellationToken cancellationToken)
        => StartAsync(kind, subjectId, auditEvent, null, cancellationToken);

    public Task<BackgroundTaskTicket?> StartAsync(
        BackgroundTaskKind kind,
        int subjectId,
        Func<int, SecurityAuditEntry>? auditEvent,
        BackgroundTaskGrant? grant,
        CancellationToken cancellationToken)
        => StartAsync(kind, subjectId, auditEvent, grant, null, cancellationToken);

    public async Task<BackgroundTaskTicket?> StartAsync(
        BackgroundTaskKind kind,
        int subjectId,
        Func<int, SecurityAuditEntry>? auditEvent,
        BackgroundTaskGrant? grant,
        Func<BeaconContext, int, CancellationToken, Task>? bind,
        CancellationToken cancellationToken)
    {
        var executor = ExecutorOf(kind)
            ?? throw new InvalidOperationException($"No background task executor is registered for {kind}.");
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await GiveUpAbandonedAsync(kind, subjectId, executor, now, cancellationToken);

        var task = new BackgroundTask
        {
            Kind = kind,
            SubjectId = subjectId,
            RequestedByUserId = (await actorAccessor.GetCurrentAsync(cancellationToken)).BeaconUserId,
            State = BackgroundTaskState.Queued,
            CreatedTime = now,
            PermissionSource = grant?.Source,
            RequesterStampHash = grant?.RequesterStampHash
        };
        if (!await TryAddAsync(task, auditEvent, bind, cancellationToken))
        {
            return null;
        }

        string? jobId;
        try
        {
            jobId = await scheduler.EnqueueBackgroundTask(task.Id, HubUserId());
        }
        catch (Exception ex)
        {
            logger.LogError("Background task {TaskId} ({Kind}) could not be handed to the job runner ({Failure}).", task.Id, kind, FailureCodes.Describe(ex));
            await FailAsync(executor, new BackgroundTaskContext(task.Id, subjectId, task.RequestedByUserId), BackgroundTaskState.Queued, BackgroundTaskFailureCodes.EnqueueFailed);
            throw;
        }

        if (jobId == null)
        {
            return await RunInRequestAsync(task.Id, kind, subjectId, cancellationToken);
        }

        await using (var context = await contextFactory.CreateDbContextAsync(CancellationToken.None))
        {
            // The job may already be running: the job id is written whatever the state.
            await context.BackgroundTasks
                .Where(x => x.Id == task.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.JobId, jobId), CancellationToken.None);
        }

        return new BackgroundTaskTicket(task.Id, jobId, BackgroundTaskState.Queued);
    }

    public async Task ExecuteAsync(int taskId, CancellationToken cancellationToken)
    {
        BackgroundTaskContext? task;
        BackgroundTaskKind kind;
        string? requestedByExternalId;
        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            var row = await context.BackgroundTasks
                .AsNoTracking()
                .Where(x => x.Id == taskId)
                .Select(x =>
                    new
                    {
                        x.Kind,
                        x.SubjectId,
                        x.RequestedByUserId,
                        RequestedByExternalId = context.Users
                            .Where(y => y.Id == x.RequestedByUserId)
                            .Select(y => y.ExternalId)
                            .FirstOrDefault()
                    })
                .FirstOrDefaultAsync(cancellationToken);
            if (row == null)
            {
                logger.LogWarning("Background task {TaskId} does not exist; nothing to run.", taskId);
                return;
            }

            task = new BackgroundTaskContext(taskId, row.SubjectId, row.RequestedByUserId);
            kind = row.Kind;
            requestedByExternalId = row.RequestedByExternalId;
        }

        if (!await ClaimAsync(taskId, cancellationToken))
        {
            logger.LogInformation("Background task {TaskId} is no longer queued; not run.", taskId);
            return;
        }

        var executor = ExecutorOf(kind);
        if (executor == null)
        {
            logger.LogError("No background task executor is registered for {Kind}; task {TaskId} failed.", kind, taskId);
            await FinishAsync(taskId, BackgroundTaskState.Running, BackgroundTaskState.Failed, BackgroundTaskFailureCodes.NoExecutor, null);
            return;
        }

        // The task is claimed: whatever fails from here on closes it, so it never stays running.
        bool runsAsRequester;
        try
        {
            runsAsRequester = await RunsAsRequesterAsync(task, kind, requestedByExternalId, cancellationToken);
        }
        catch (Exception ex)
        {
            var code = BackgroundTaskFailureCodes.Of(ex);
            logger.LogWarning("Background task {TaskId} ({Kind}) failed before it ran: {FailureCode} ({Failure}).", taskId, kind, code, FailureCodes.Describe(ex));
            await DiscardAsync(executor, task);
            await FailAsync(executor, task, BackgroundTaskState.Running, code);
            throw;
        }

        if (!runsAsRequester)
        {
            await DiscardAsync(executor, task);
            await SkipAsync(executor, task, BackgroundTaskFailureCodes.Forbidden);
            return;
        }

        BackgroundTaskOutcome outcome;
        try
        {
            outcome = await executor.ExecuteAsync(task, cancellationToken);
        }
        catch (Exception ex)
        {
            var code = BackgroundTaskFailureCodes.Of(ex);
            logger.LogWarning("Background task {TaskId} ({Kind}) failed: {FailureCode} ({Failure}).", taskId, kind, code, FailureCodes.Describe(ex));
            await FinishAsync(taskId, BackgroundTaskState.Running, BackgroundTaskState.Failed, code, null);
            throw;
        }

        if (outcome.SkippedCode != null)
        {
            logger.LogInformation("Background task {TaskId} ({Kind}) skipped: {FailureCode}.", taskId, kind, outcome.SkippedCode);
            await SkipAsync(executor, task, outcome.SkippedCode);
            return;
        }

        await FinishAsync(taskId, BackgroundTaskState.Running, BackgroundTaskState.Succeeded, null, outcome.WarningCount);
    }

    public async Task<BackgroundTaskStatus?> GetStatusAsync(BackgroundTaskKind kind, int subjectId, int taskId, CancellationToken cancellationToken)
    {
        await ReleaseAbandonedAsync(kind, subjectId, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.BackgroundTasks
            .AsNoTracking()
            .Where(x => x.Id == taskId)
            .Where(x => x.Kind == kind)
            .Where(x => x.SubjectId == subjectId)
            .Select(x =>
                new BackgroundTaskStatus(
                    x.Id,
                    x.JobId,
                    x.State,
                    x.CreatedTime,
                    x.StartedTime,
                    x.FinishedTime,
                    x.FailureCode,
                    x.WarningCount))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> IsActiveAsync(BackgroundTaskKind kind, int subjectId, CancellationToken cancellationToken)
    {
        await ReleaseAbandonedAsync(kind, subjectId, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await UnfinishedOf(context, kind, subjectId)
            .AnyAsync(cancellationToken);
    }

    // The id the hub addresses the caller by (the same resolver as Beacon.Api's HubUserIdProvider), so the job's
    // JobStatusChanged events reach the user who started it and nobody else; none for an API key or an MCP caller.
    private string? HubUserId()
    {
        var id = BeaconHubUserId.Of(requestPrincipal.User);

        return string.IsNullOrWhiteSpace(id) ? null : id;
    }

    // The tasks of the kind on the subject that hold it: queued or running (the unique index's filter).
    private static IQueryable<BackgroundTask> UnfinishedOf(BeaconContext context, BackgroundTaskKind kind, int subjectId)
        => context.BackgroundTasks
            .Where(x => x.Kind == kind)
            .Where(x => x.SubjectId == subjectId)
            .Where(x => x.State == BackgroundTaskState.Queued || x.State == BackgroundTaskState.Running);

    // Gives up the subject's abandoned tasks as a start would, when the kind has an executor (none has no limit to judge by).
    private async Task ReleaseAbandonedAsync(BackgroundTaskKind kind, int subjectId, CancellationToken cancellationToken)
    {
        var executor = ExecutorOf(kind);
        if (executor != null)
        {
            await GiveUpAbandonedAsync(kind, subjectId, executor, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        }
    }

    // A task its job runner stopped running would hold the subject forever: give it up once it is past its kind's limit,
    // or, still queued without a job, past LostAfter.
    private async Task GiveUpAbandonedAsync(BackgroundTaskKind kind, int subjectId, IBackgroundTaskExecutor executor, DateTime now, CancellationToken cancellationToken)
    {
        var abandonedBefore = now - executor.AbandonAfter;
        var lostBefore = now - (LostAfter < executor.AbandonAfter ? LostAfter : executor.AbandonAfter);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await UnfinishedOf(context, kind, subjectId)
            .Where(x => (x.HeartbeatTime ?? x.StartedTime ?? x.CreatedTime) < abandonedBefore
                || (x.State == BackgroundTaskState.Queued && x.JobId == null && x.CreatedTime < lostBefore))
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.State, BackgroundTaskState.Failed)
                    .SetProperty(y => y.FinishedTime, now)
                    .SetProperty(y => y.FailureCode, BackgroundTaskFailureCodes.Abandoned),
                cancellationToken);

        if (executor is IReconcilingBackgroundTaskExecutor reconciling)
        {
            await GiveUpEndedAsync(context, kind, subjectId, reconciling, now, cancellationToken);
        }
    }

    // A running task whose work has ended by its own record (the job runner stopped after or before it) is given up now;
    // written only while it is still running from the same start, so a task that finished meanwhile keeps its outcome.
    private static async Task GiveUpEndedAsync(
        BeaconContext context,
        BackgroundTaskKind kind,
        int subjectId,
        IReconcilingBackgroundTaskExecutor executor,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var running = await context.BackgroundTasks
            .AsNoTracking()
            .Where(x => x.Kind == kind)
            .Where(x => x.SubjectId == subjectId)
            .Where(x => x.State == BackgroundTaskState.Running)
            .Where(x => x.StartedTime != null)
            .Select(x =>
                new
                {
                    x.Id,
                    x.StartedTime,
                    x.HeartbeatTime
                })
            .FirstOrDefaultAsync(cancellationToken);
        if (running == null || !await executor.HasEndedAsync(subjectId, running.StartedTime!.Value, running.HeartbeatTime, cancellationToken))
        {
            return;
        }

        await context.BackgroundTasks
            .Where(x => x.Id == running.Id)
            .Where(x => x.State == BackgroundTaskState.Running)
            .Where(x => x.StartedTime == running.StartedTime)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.State, BackgroundTaskState.Failed)
                    .SetProperty(y => y.FinishedTime, now)
                    .SetProperty(y => y.FailureCode, BackgroundTaskFailureCodes.Abandoned),
                cancellationToken);
    }

    private IBackgroundTaskExecutor? ExecutorOf(BackgroundTaskKind kind)
        => executors
            .Where(x => x.Kind == kind)
            .FirstOrDefault();

    // The unique index on unfinished tasks refuses a second queued or running task of the kind on the subject. The start's
    // audit event, and what marks the task's own rows, commit with the task, before the job runner has it.
    private async Task<bool> TryAddAsync(
        BackgroundTask task,
        Func<int, SecurityAuditEntry>? auditEvent,
        Func<BeaconContext, int, CancellationToken, Task>? bind,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            if (bind != null)
            {
                await securityAudit.SaveWithEventsAsync(
                    context,
                    async () =>
                    {
                        // A retried attempt inserts the task again, under a new id.
                        task.Id = 0;
                        context.BackgroundTasks.Add(task);
                        await context.SaveChangesAsync(cancellationToken);
                        await bind(context, task.Id, cancellationToken);

                        return task.Id;
                    },
                    x => auditEvent == null ? [] : [auditEvent(x)],
                    cancellationToken);

                return true;
            }

            context.BackgroundTasks.Add(task);
            if (auditEvent == null)
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            else
            {
                await securityAudit.SaveWithEventsAsync(context, () => [auditEvent(task.Id)], cancellationToken);
            }

            return true;
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            return false;
        }
    }

    // No job runner: the request runs it. Its failure is on the task (and in the log), which the ticket reports.
    private async Task<BackgroundTaskTicket> RunInRequestAsync(int taskId, BackgroundTaskKind kind, int subjectId, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync(taskId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Recorded on the task and logged by ExecuteAsync.
        }

        var status = await GetStatusAsync(kind, subjectId, taskId, CancellationToken.None);

        return new BackgroundTaskTicket(taskId, null, status?.State ?? BackgroundTaskState.Failed);
    }

    // Work done for a user runs as that user as they are now (§1.13), set before anything in the scope resolves its caller;
    // in a request (a host without a job runner) the request's caller is the user who started it. False when the run may
    // not go on as that user. A scope its caller already set to run as someone (the nightly knowledge source sync sets
    // each source's creator before it starts the task, and runs it in that scope when the host has no job runner) is not
    // set again, which the scope refuses: the check by Users.Id below still holds whoever it was set to.
    private async Task<bool> RunsAsRequesterAsync(BackgroundTaskContext task, BackgroundTaskKind kind, string? requestedByExternalId, CancellationToken cancellationToken)
    {
        if (requestPrincipal.HasRequest || task.RequestedByUserId == null)
        {
            return true;
        }

        if (string.IsNullOrEmpty(requestedByExternalId))
        {
            logger.LogWarning(
                "Background task {TaskId} ({Kind}) skipped: the user who started it ({UserId}) no longer exists.",
                task.TaskId,
                kind,
                task.RequestedByUserId);
            return false;
        }

        if (!runAs.IsSet)
        {
            runAs.RunAs(requestedByExternalId);
        }

        // The run resolves its owner by external id; it must be the very user who started the task (by Users.Id), never
        // another stored user that carries the same external id now, nor whoever a scope set before was set to.
        if ((await actorAccessor.GetCurrentAsync(cancellationToken)).BeaconUserId != task.RequestedByUserId)
        {
            logger.LogWarning(
                "Background task {TaskId} ({Kind}) skipped: the user who started it ({UserId}) no longer resolves to itself.",
                task.TaskId,
                kind,
                task.RequestedByUserId);
            return false;
        }

        return true;
    }

    private async Task<bool> ClaimAsync(int taskId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var claimed = await context.BackgroundTasks
            .Where(x => x.Id == taskId)
            .Where(x => x.State == BackgroundTaskState.Queued)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.State, BackgroundTaskState.Running)
                    .SetProperty(y => y.StartedTime, now),
                cancellationToken);

        return claimed == 1;
    }

    // While the task still holds its subject, so what it deletes is this task's own.
    private async Task DiscardAsync(IBackgroundTaskExecutor executor, BackgroundTaskContext task)
    {
        try
        {
            await executor.DiscardAsync(task);
        }
        catch (Exception ex)
        {
            logger.LogWarning("What background task {TaskId} ({Kind}) left could not be deleted ({Failure}).", task.TaskId, executor.Kind, FailureCodes.Describe(ex));
        }
    }

    // Records a task that ran nothing, and its kind's security event for that (ids and codes only).
    private async Task SkipAsync(IBackgroundTaskExecutor executor, BackgroundTaskContext task, string code)
    {
        await FinishAsync(task.TaskId, BackgroundTaskState.Running, BackgroundTaskState.Skipped, code, null);

        var skipped = executor.SkippedEvent(task, code);
        if (skipped != null)
        {
            await securityAudit.RecordAsync(await InProjectAsync(executor, task, skipped), CancellationToken.None);
        }
    }

    // Records a task that failed before its executor ran, and its kind's security event for that. A task that left the state
    // meanwhile (the job runner had taken it after all) has its own outcome, and event.
    private async Task FailAsync(IBackgroundTaskExecutor executor, BackgroundTaskContext task, BackgroundTaskState from, string code)
    {
        if (await FinishAsync(task.TaskId, from, BackgroundTaskState.Failed, code, null)
            && executor.FailedEvent(task, code) is { } failed)
        {
            await securityAudit.RecordAsync(await InProjectAsync(executor, task, failed), CancellationToken.None);
        }
    }

    // The event matters more than its project: one that cannot be read is left out.
    private async Task<SecurityAuditEntry> InProjectAsync(IBackgroundTaskExecutor executor, BackgroundTaskContext task, SecurityAuditEntry entry)
    {
        if (entry.ProjectId != null)
        {
            return entry;
        }

        try
        {
            return entry.InProject(await executor.ProjectOfAsync(task));
        }
        catch (Exception ex)
        {
            logger.LogWarning("The project of background task {TaskId} ({Kind}) could not be read ({Failure}).", task.TaskId, executor.Kind, FailureCodes.Describe(ex));

            return entry;
        }
    }

    // Written whether or not the caller was cancelled: a task must not stay running because its run was. A running task's
    // own outcome also replaces an abandoned verdict given while it still ran (a stalled write, a reconciliation that came
    // too early): what the work did is what the task reads.
    private async Task<bool> FinishAsync(int taskId, BackgroundTaskState from, BackgroundTaskState to, string? failureCode, int? warningCount)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var overridesAbandoned = from == BackgroundTaskState.Running;
        await using var context = await contextFactory.CreateDbContextAsync(CancellationToken.None);
        var finished = await context.BackgroundTasks
            .Where(x => x.Id == taskId)
            .Where(x => x.State == from
                || (overridesAbandoned && x.State == BackgroundTaskState.Failed && x.FailureCode == BackgroundTaskFailureCodes.Abandoned))
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.State, to)
                    .SetProperty(y => y.FinishedTime, now)
                    .SetProperty(y => y.FailureCode, failureCode)
                    .SetProperty(y => y.WarningCount, warningCount),
                CancellationToken.None);

        return finished > 0;
    }
}
