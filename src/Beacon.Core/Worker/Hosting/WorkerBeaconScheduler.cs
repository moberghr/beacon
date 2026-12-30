namespace Beacon.Core.Worker.Hosting;

/// <summary>
/// The <see cref="IBeaconScheduler"/> of a worker that registers none: every call that would register or enqueue a job
/// refuses, so nothing is scheduled where no job runner would see it. The members whose contract has an answer for a host
/// without such a job keep it: a background task, and the embedding of written documents, run in the job that started them.
/// </summary>
internal sealed class WorkerBeaconScheduler : IBeaconScheduler
{
    internal const string Message =
        "This process was registered with AddBeaconWorker without a scheduler, so it schedules nothing. "
        + "Register one with options.AddBeaconScheduler<T>() if its jobs must enqueue further jobs, or schedule from the web host.";

    public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => throw Refusal();

    public Task Remove(int subscriptionId, string subscriptionName) => throw Refusal();

    public Task AddOrUpdateDataQualityJob(int contractId, string contractName, string cron) => throw Refusal();

    public Task RemoveDataQualityJob(int contractId, string contractName) => throw Refusal();

    public Task<string> EnqueueProjectDocumentation(int projectId, int userId, string? notifyUserId) => throw Refusal();

    public Task<string> EnqueueAiActorThinkCycle(int actorId, int subscriptionId) => throw Refusal();

    public Task<string> EnqueueMcpEval(int runId) => throw Refusal();

    private static NotSupportedException Refusal() => new(Message);
}
