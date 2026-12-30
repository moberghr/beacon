using Microsoft.EntityFrameworkCore;
using Beacon.Core.Worker;
using Beacon.SampleProject.Warp;
using Beacon.SampleProject.Warp.Jobs;
using Warp.Core;
using Warp.Core.Concurrency;
using Warp.Core.Data.Entities;
using Warp.Core.Helper;

namespace Beacon.SampleProject.Services;

/// <summary>
/// Warp-backed implementation of <see cref="IBeaconScheduler"/>. Recurring subscription and
/// data-quality work becomes Warp recurring-job definitions; fire-and-forget AI work becomes
/// enqueued Warp jobs. Returns the Warp job id (a GUID) as the string the UI correlates
/// JobStatusChanged push events by. Recurring jobs are keyed by the STABLE entity id (never the
/// mutable name) so a rename can't desync the add/update key from the remove key — removal looks the
/// definition up by that name via the Warp context (Warp's DeleteRecurringJob is id-based).
/// </summary>
public sealed class BeaconScheduler(
    IPublisher publisher,
    IRecurringJobPublisher recurringJobPublisher,
    WarpDbContext warpDbContext) : IBeaconScheduler
{
    public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron)
        => recurringJobPublisher.AddOrUpdateRecurringJob(
            new ExecuteSubscriptionQueryJob { SubscriptionId = subscriptionId },
            CompileSubscriptionJobKey(subscriptionId),
            cron);

    public Task Remove(int subscriptionId, string subscriptionName)
        => RemoveRecurringJobByName(CompileSubscriptionJobKey(subscriptionId));

    public Task AddOrUpdateDataQualityJob(int contractId, string contractName, string cron)
        => recurringJobPublisher.AddOrUpdateRecurringJob(
            new EvaluateDataContractJob { ContractId = contractId },
            CompileDataQualityJobKey(contractId),
            cron);

    public Task RemoveDataQualityJob(int contractId, string contractName)
        => RemoveRecurringJobByName(CompileDataQualityJobKey(contractId));

    public async Task<string> EnqueueProjectDocumentation(int projectId, int userId, string? notifyUserId)
    {
        var jobId = await publisher.Enqueue(
            new GenerateProjectDocumentationJob { ProjectId = projectId, UserId = userId },
            NotifyingParameters(notifyUserId));
        await publisher.SaveChangesAsync();

        return jobId.ToString();
    }

    public async Task<string?> EnqueueBackgroundTask(int taskId, string? notifyUserId)
    {
        var jobId = await publisher.Enqueue(new RunBackgroundTaskJob { TaskId = taskId }, NotifyingParameters(notifyUserId));
        await publisher.SaveChangesAsync();

        return jobId.ToString();
    }

    public async Task<string> EnqueueAiActorThinkCycle(int actorId, int subscriptionId)
    {
        var jobId = await publisher.Enqueue(new AiActorThinkCycleJob { ActorId = actorId, SubscriptionId = subscriptionId });
        await publisher.SaveChangesAsync();

        return jobId.ToString();
    }

    public async Task<string> EnqueueMcpEval(int runId)
    {
        var jobId = await publisher.Enqueue(new RunMcpEvalJob { RunId = runId });
        await publisher.SaveChangesAsync();

        return jobId.ToString();
    }

    public async Task<string?> EnqueueMetadataRefresh(int dataSourceId)
    {
        var jobId = await publisher.Enqueue(new RefreshDataSourceMetadataJob { DataSourceId = dataSourceId });
        await publisher.SaveChangesAsync();

        return jobId.ToString();
    }

    public bool IndexesDocumentsInBackground => true;

    // One key per project, in place of the job's static one: projects index side by side, two runs of one project do not.
    public async Task<string?> EnqueueDocumentIndexing(int projectId)
    {
        var jobId = await publisher.Enqueue(
            new IndexImportedDocumentsJob { ProjectId = projectId },
            new JobParameters().WithMutex($"{IndexImportedDocumentsJob.Name}-{projectId}", ConcurrencyMode.Wait));
        await publisher.SaveChangesAsync();

        return jobId.ToString();
    }

    // Tags the job with the enqueueing user so JobStatusChangedBehavior publishes JobStatusChanged events to
    // /beacon/api/hub for that user only (PII guard, §1.11).
    private static JobParameters NotifyingParameters(string? notifyUserId)
    {
        var jobParameters = new JobParameters();
        if (!string.IsNullOrWhiteSpace(notifyUserId))
        {
            jobParameters.Metadata = new Dictionary<string, object> { ["BeaconUserId"] = notifyUserId };
        }

        return jobParameters;
    }

    private async Task RemoveRecurringJobByName(string name)
    {
        var recurringJob = await warpDbContext.Set<RecurringJob>()
            .Where(x => x.Name == name)
            .FirstOrDefaultAsync();
        if (recurringJob == null)
        {
            return;
        }

        warpDbContext.Set<RecurringJob>().Remove(recurringJob);
        await warpDbContext.SaveChangesAsync();
    }

    // Keyed on the stable entity id ONLY. The display name is intentionally excluded: it is user-mutable
    // (a subscription's query or a data contract can be renamed), and a name baked into the key would make
    // AddOrUpdate after a rename create a second definition while Remove fails to find the original.
    private static string CompileSubscriptionJobKey(int subscriptionId)
        => $"subscription-{subscriptionId}";

    private static string CompileDataQualityJobKey(int contractId)
        => $"dq-{contractId}";
}
