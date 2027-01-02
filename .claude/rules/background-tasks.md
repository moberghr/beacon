---
paths:
  - "src/Beacon.Core/{BackgroundTasks,Worker}/**"
  - "src/Beacon.Core/Data/Enums/BackgroundTaskKind.cs"
  - "src/Beacon.Core/Data/Entities/BackgroundTask.cs"
  - "src/Beacon.{Core,AI}/**/*TaskExecutor.cs"
  - "src/Beacon.SampleProject/Warp/**"
  - "src/**/ImportedDocumentIndexing*.cs"
  - "src/Beacon.Tests/Unit/{BackgroundTasks,Warp}/**"
---

# Background tasks

> §2.15 in detail — long work a user starts and follows. The Warp rules every job follows are §2.15 (`architecture.md`) and §6.4 (`performance.md`).

Long work a user starts and follows (`BackgroundTaskKind`: `MetadataRefresh`, `AiActorThink`, `MigrationRun`, `RepositoryScan`, `DocumentationGeneration`, `KnowledgeSourceSync`) goes through the shared background-task helper in `src/Beacon.Core/BackgroundTasks/`:
- the handler calls `IBackgroundTaskService.StartAsync(kind, subjectId, auditEvent)` (records a queued `BackgroundTask` row with the start's security event in one save, before the hand-over;
- one queued or running per kind and subject, unique filtered index; refused → null → 429;
- a queued row without a job id is given up after 5 minutes, any unfinished one past its kind's limit, on the next start or status read)
- and returns its ticket as `202`;
- the host runs it through `IBeaconScheduler.EnqueueBackgroundTask(taskId, notifyUserId)` (one `RunBackgroundTaskJob`; `null` from a host without it runs the task in the request);
- the job runs as the user who started it (`IRunAsScope`, set by the service from `RequestedByUserId`; a gone user → `Skipped`/`forbidden`; no stored requester → the job's system scope)
- and the kind's `IBackgroundTaskExecutor` re-checks that user's access with `IExecutionAccessCheck` right before the work (refused → `BackgroundTaskOutcome.Skipped`, recorded as `Skipped`, the job does not fail);
- state is read through a route of the resource it works on that runs that resource's project check,
- and `JobStatusChanged` reaches the starter (`notifyUserId` = `BeaconHubUserId.Of(principal)`, the same resolver as `HubUserIdProvider`: the session's external id, none for API keys and MCP callers).
- A new kind adds an enum value, an executor and its start/status routes — no new scheduler member or Warp job.

## §2.15 Indexing of imported documents

- **Embedding of written imported documents** is no background task of a user (nobody starts or follows it): after its commit a write marks the project (`Project.DocumentIndexingQueuedTime`, a conditional update; a mark older than 10 minutes counts as lost) and only the write that set the mark calls `IBeaconScheduler.EnqueueDocumentIndexing(projectId)` (`ImportedDocumentIndexing.AfterWriteAsync`); the job (`IndexImportedDocumentsJob`, a mutex key per project in Wait mode, never Skip) clears the mark BEFORE it reads what is pending, so no write is missed. A scheduler whose `IndexesDocumentsInBackground` is false (the default), or a hand-over that fails, embeds in the request. A document's state (`DocumentIndexingState`) is derived from its chunks and vectors, never stored.
