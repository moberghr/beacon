using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.SecurityAudit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Beacon.Core.KnowledgeSources;

/// <summary>
/// The scheduled (nightly) sync of every Confluence and website source, for a host's recurring job: it starts one
/// <see cref="BackgroundTaskKind.KnowledgeSourceSync"/> task per live source (not archived, not disabled, in a live project),
/// each requested by the source's creator, and returns once they are handed to the job runner. The task path does the rest
/// as for a sync a person starts: one sync per source at a time, the creator's access checked again right before the work
/// (refused → recorded as skipped), heartbeat, the sync's own security events. Starts none of a type
/// whose lock (<c>Beacon:KnowledgeSources:Enabled</c>, <c>:Website:Enabled</c>) is off. Each run first deletes uploaded files older than a day that no task read.
/// </summary>
public interface IKnowledgeSourceScheduledSync
{
    Task<KnowledgeSourceScheduledSyncResult> RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// What one scheduled run did: the syncs it started, the sources that already had one queued or running, those it skipped
/// because there was nobody to run them as, and those whose start failed.
/// </summary>
public sealed record KnowledgeSourceScheduledSyncResult(int Started, int AlreadyRunning, int Skipped, int Failed)
{
    public static readonly KnowledgeSourceScheduledSyncResult None = new(0, 0, 0, 0);
}

/// <summary>
/// <see cref="IKnowledgeSourceScheduledSync"/> over <see cref="IBackgroundTaskService"/>. Each source gets its own DI scope set
/// to run as the source's creator (<see cref="IRunAsScope"/>) before anything in it resolves its caller, so the task records
/// the creator as its requester and its job runs as them (§1.13). A source without a stored creator, or whose creator is no
/// stored user any more, has nobody to run as: a task started for it would record no requester and run in the job's system
/// scope, so none is started and the skip is on record (<c>knowledge_sources.sync_skipped</c>, reason
/// <see cref="BackgroundTaskFailureCodes.Forbidden"/>). A creator who is disabled or lost access is still the requester, and
/// the task's own re-check skips it. A source whose start fails is logged by its id and failure code and the next one still
/// starts; the caller's cancellation ends the run.
/// </summary>
internal sealed class KnowledgeSourceScheduledSync(
    IDbContextFactory<BeaconContext> contextFactory,
    IServiceScopeFactory scopeFactory,
    IOptions<KnowledgeSourceOptions> options,
    ILogger<KnowledgeSourceScheduledSync> logger) : IKnowledgeSourceScheduledSync
{
    /// <summary>The <c>trigger</c> code the scheduled run's security events carry.</summary>
    internal const string ScheduledTrigger = "scheduled";

    /// <summary>How old an uploaded file no task ever read is when this run deletes it.</summary>
    internal static readonly TimeSpan UploadKeptFor = TimeSpan.FromDays(1);

    private enum StartOutcome
    {
        Started,
        AlreadyRunning,
        Skipped
    }

    public async Task<KnowledgeSourceScheduledSyncResult> RunAsync(CancellationToken cancellationToken)
    {
        await DeleteLeftUploadsAsync(cancellationToken);

        if (!options.Value.ReachesSites)
        {
            logger.LogDebug("Knowledge sources are off (Beacon:KnowledgeSources:Enabled, Beacon:KnowledgeSources:Website:Enabled); the scheduled sync starts nothing.");

            return KnowledgeSourceScheduledSyncResult.None;
        }

        var sources = await LiveSourcesAsync(cancellationToken);
        var started = 0;
        var alreadyRunning = 0;
        var skipped = 0;
        var failed = 0;
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                switch (await StartAsCreatorAsync(source, cancellationToken))
                {
                    case StartOutcome.Started:
                        started++;
                        break;
                    case StartOutcome.AlreadyRunning:
                        alreadyRunning++;
                        break;
                    default:
                        skipped++;
                        break;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogError(
                    "The scheduled sync of knowledge source {KnowledgeSourceId} could not be started ({Failure}).",
                    source.Id,
                    FailureCodes.Describe(ex));
            }
        }

        logger.LogInformation(
            "Scheduled knowledge source sync: {Started} started, {AlreadyRunning} already running, {Skipped} skipped, {Failed} failed to start.",
            started,
            alreadyRunning,
            skipped,
            failed);

        return new KnowledgeSourceScheduledSyncResult(started, alreadyRunning, skipped, failed);
    }

    // An uploaded file is deleted by its own task; one left behind (the process stopped before the task ran, or the user who
    // uploaded it is gone) is deleted here, whatever is switched on. A failure is logged and the syncs still start.
    private async Task DeleteLeftUploadsAsync(CancellationToken cancellationToken)
    {
        var cutoff = DateTime.UtcNow - UploadKeptFor;
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
            var deleted = await context.ProjectDocumentUploads
                .Where(x => x.CreatedTime < cutoff)
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted > 0)
            {
                logger.LogInformation("Deleted {Count} uploaded files that were never read.", deleted);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError("Uploaded files that were never read could not be deleted ({Failure}).", FailureCodes.Describe(ex));
        }
    }

    // Live sources in id order: not archived (the global filter; restating it here makes EF read the whole query as FALSE),
    // of a type that syncs and is on, not disabled, in a project that is not archived (the Projects filter).
    private async Task<List<ScheduledSource>> LiveSourcesAsync(CancellationToken cancellationToken)
    {
        var types = new[] { KnowledgeSourceType.Confluence, KnowledgeSourceType.Website }
            .Where(options.Value.IsEnabled)
            .ToList();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectKnowledgeSources
            .Where(x => x.DisabledTime == null)
            .Where(x => types.Contains(x.Type))
            .Where(x => context.Projects.Any(y => y.Id == x.ProjectId))
            .OrderBy(x => x.Id)
            .Select(x =>
                new ScheduledSource(
                    x.Id,
                    x.ProjectId,
                    x.CreatedByUserId))
            .ToListAsync(cancellationToken);
    }

    private async Task<StartOutcome> StartAsCreatorAsync(ScheduledSource source, CancellationToken cancellationToken)
    {
        // A scope runs as one owner, set before anything in it resolves its caller.
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<IRunAsScope>().RunAs(source.CreatedByUserId);

        var creator = await services.GetRequiredService<IBeaconActorAccessor>().GetCurrentAsync(cancellationToken);
        if (creator.BeaconUserId == null)
        {
            logger.LogWarning(
                "The scheduled sync of knowledge source {KnowledgeSourceId} was skipped: it has no stored creator to run as.",
                source.Id);
            await services.GetRequiredService<ISecurityAuditRecorder>().RecordAsync(SkippedEvent(source), CancellationToken.None);

            return StartOutcome.Skipped;
        }

        var ticket = await services.GetRequiredService<IBackgroundTaskService>().StartAsync(
            BackgroundTaskKind.KnowledgeSourceSync,
            source.Id,
            taskId => RequestedEvent(source, taskId),
            cancellationToken);
        if (ticket == null)
        {
            logger.LogInformation(
                "The scheduled sync of knowledge source {KnowledgeSourceId} was not started: a sync is already queued or running.",
                source.Id);

            return StartOutcome.AlreadyRunning;
        }

        return StartOutcome.Started;
    }

    // The start, on record with its task as a person's start is (the actor is the system acting for the creator).
    private static SecurityAuditEntry RequestedEvent(ScheduledSource source, int taskId)
        => new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceSyncRequested)
            .On(SecurityAuditResources.KnowledgeSource, source.Id)
            .InProject(source.ProjectId)
            .With(new SecurityAuditDetails()
                .Add("taskId", taskId)
                .AddCode("trigger", ScheduledTrigger));

    // A source the run did not start a task for: nobody to run it as.
    private static SecurityAuditEntry SkippedEvent(ScheduledSource source)
        => new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceSyncSkipped)
            .On(SecurityAuditResources.KnowledgeSource, source.Id)
            .InProject(source.ProjectId)
            .Ending(SecurityAuditOutcomes.Refused)
            .With(new SecurityAuditDetails()
                .AddCode("reason", BackgroundTaskFailureCodes.Forbidden)
                .AddCode("trigger", ScheduledTrigger));

    private sealed record ScheduledSource(int Id, int ProjectId, string? CreatedByUserId);
}
