using Beacon.Core.HostDocs;
using Beacon.Core.Worker;
using Warp.Core.Handlers;
using Warp.Core.Concurrency;
using Warp.Core.Timeout;

namespace Beacon.SampleProject.Warp.Jobs;

// Tier-3 knowledge-base background jobs (⑨ chunking + top-K, ⑩ contextual retrieval). The handler forwards
// through the IJobService facade (like every sibling maintenance job in McpMaintenanceJobs) — a re-index
// chunks each project's latest documentation, optionally prepends an LLM-generated contextual blurb, embeds
// the chunks, and upserts them into McpDocChunk + McpEmbedding.

// Skip: a run that finds the previous one still going is dropped, not requeued, so the work waits for the next cron tick.
[Timeout(3600, Mode = TimeoutMode.Fail)]
[Mutex("mcp-docchunk-reindex", Mode = ConcurrencyMode.Skip)]
public sealed class ReindexDocChunksJob : IJob;

public sealed class ReindexDocChunksJobHandler(IJobService jobService) : IJobHandler<ReindexDocChunksJob>
{
    public Task HandleAsync(ReindexDocChunksJob message, CancellationToken ct) => jobService.ReindexDocChunks(ct);
}

// Embeds the imported documents a project's writes left pending, enqueued by IBeaconScheduler.EnqueueDocumentIndexing. The
// scheduler gives each job its project's own key. Wait, not Skip: a run that finds the project's previous one still going
// may cover documents that one has already passed, so it is requeued. What a run that fails or times out leaves is embedded
// by the next write's job or by ReindexDocChunksJob.
[Timeout(3600, Mode = TimeoutMode.Fail)]
[Mutex(IndexImportedDocumentsJob.Name, Mode = ConcurrencyMode.Wait)]
public sealed class IndexImportedDocumentsJob : IJob
{
    public const string Name = "imported-document-indexing";

    public int ProjectId { get; init; }
}

public sealed class IndexImportedDocumentsJobHandler(IImportedDocumentIndexer indexer) : IJobHandler<IndexImportedDocumentsJob>
{
    public Task HandleAsync(IndexImportedDocumentsJob message, CancellationToken ct) => indexer.RunAsync(message.ProjectId, ct);
}
