using Beacon.Core.KnowledgeSources;
using Warp.Core.Concurrency;
using Warp.Core.Handlers;
using Warp.Core.Timeout;

namespace Beacon.SampleProject.Warp.Jobs;

// Nightly knowledge-source sync (Beacon:KnowledgeSources): starts one background sync task per live source, each requested
// by the source's creator (IKnowledgeSourceScheduledSync, Core); every task then runs as its own RunBackgroundTaskJob as that
// creator, re-checks their access and is recorded as synced or skipped. Starts nothing while the deployment lock is off.
// Starting the tasks takes seconds (the syncs run in their own jobs); a run that finds the previous one still going is
// dropped, not requeued, and the next night's run starts what it left.
[Timeout(SyncKnowledgeSourcesJob.TimeoutSeconds, Mode = TimeoutMode.Fail)]
[Mutex(SyncKnowledgeSourcesJob.Name, Mode = ConcurrencyMode.Skip)]
public sealed class SyncKnowledgeSourcesJob : IJob
{
    public const string Name = "knowledge-source-sync";
    public const int TimeoutSeconds = 1800;
}

public sealed class SyncKnowledgeSourcesJobHandler(IKnowledgeSourceScheduledSync scheduledSync)
    : IJobHandler<SyncKnowledgeSourcesJob>
{
    public Task HandleAsync(SyncKnowledgeSourcesJob message, CancellationToken cancellationToken)
        => scheduledSync.RunAsync(cancellationToken);
}
