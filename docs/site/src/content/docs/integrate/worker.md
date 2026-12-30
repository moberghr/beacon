---
title: Worker process
description: "Run Beacon's jobs in a process of their own with AddBeaconWorker: what it registers, which settings must match the web host, what is checked at startup, and what each job calls."
---

Beacon's jobs can run in a process that serves none of Beacon's routes: a .NET Worker, or your application's own job host.
Register it with `AddBeaconWorker`. The web host keeps `AddBeacon` (or `AddBeaconServices`); both use the same database.

```csharp
using Beacon.AI;
using Beacon.Connector.PostgreSql;
using Beacon.Core;
using Beacon.Core.PostgreSql;

builder.Services
    .AddBeaconWorker(builder.Configuration, options =>
    {
        // The same options as in the web host.
        options.EnableUserManagement();
        options.EnableApprovalWorkflow();
    })
    .AddPostgreSqlConnector()      // every connector the web host has
    .AddAI()                       // when the web host has it
    .UsePostgreSql();
```

It needs `Moberg.Beacon.Core`, a database provider, the connectors and, for the AI jobs, `Moberg.Beacon.AI`. It does not
need `Moberg.Beacon.Api`.

| | Web host (`AddBeacon`) | Worker (`AddBeaconWorker`) |
|---|---|---|
| `IBeaconUserContext` | Registered by `Moberg.Beacon.Api` | Registered; nobody is ever signed in |
| `IBeaconScheduler` | Required | Optional (see [Scheduling from a worker](#scheduling-from-a-worker)) |
| Routes | API, UI, MCP | None. `AddApi`, `AddMcp`, `AddCookieAuth`, `AddOidc`, `AddHostUserResolver`, `AddMcpOidcCallers`, `UseBeaconPipeline` and `MapBeacon` throw |
| User management | Your choice | Required, unless you state that the web host has none |

Beacon brings no job runner here either. Your runner opens a scope per job and marks it as system work before it calls
Beacon, exactly as in the web host: `AddBeaconWorker` marks nothing for you, and an unmarked scope has no access.
→ [The system-work rule](/integrate/background-jobs/#the-system-work-rule)

Let one process create the database schema: the web host, through `UseBeacon`. Run the same Beacon version in both.

## Settings that must match

Give both processes the same `Beacon:` configuration section, and share the code that sets the options. Settings only the
web host acts on (sign-in, MCP callers, embedding, rate limits) do no harm in the worker.

These change what a job does, so a difference matters:

| Setting | When the worker differs |
|---|---|
| `Beacon:EncryptionKey`, `Beacon:PreviousEncryptionKeys`, `Beacon:Encryption:AllowLegacyCbc` | It cannot read data source connections and credentials. With another key it would also write audit rows that fail verification. **Checked at startup** |
| `EnableUserManagement(…)` | Off in the worker only: work whose owner is no stored user runs as the system instead of being skipped. **Refused at startup** |
| `EnableApprovalWorkflow(…)` with all its options | Off in the worker only: jobs deliver to recipients, and connect to data sources, nobody approved yet. **Warned about at startup** when changes are waiting |
| `Beacon:Authorization` (`RequireProjectMembership`, `Roles`) and your own `IBeaconAuthorizationProvider` or `IProjectMembershipSource` | A job checks its owner's access by other rules than the web host |
| `Beacon:Audit`, `Beacon:Mcp:CallerHashKey` | Audit rows are sealed with another key and fail verification, or are purged after another time |
| `Beacon:Profile`, `Beacon:Mcp`, `Beacon:Retention` | Other locks on read-only SQL, personal data and stored content; the purge jobs delete by the worker's windows |
| `Beacon:Query`, `Beacon:DataSources`, `Beacon:RowSecurity` | Other row, time and size limits, allowed hosts and transport rules for the SQL that jobs run |
| `Beacon:Migrations`, `Beacon:KnowledgeSources`, `Beacon:AiActors`, `Beacon:Metadata` | A task started in the web host is refused, or runs with other limits |
| `Beacon:Notifications`, `BaseUrl`, `AddEmailAdapter<T>()` | Notifications are refused, not sent, or link to another address |
| `Beacon:LLM`, `.AddAI()` and your AI provider packages | AI jobs fail or use another model |
| The connectors (`.AddPostgreSqlConnector()`, …) | Jobs on a data source of a missing engine fail |
| `ExposeDbContext<T>(…)` and its connection string | Jobs on that data source are refused, or apply another list of tables and masked columns. Call `SyncBeaconHostAsync` in the web host only |
| Services of Beacon you replaced with your own | The worker uses Beacon's |

The base URL and the LLM configuration an Admin stored in the UI need no copy: the worker reads them from the database when
it starts, and later changes as it runs.

## What is checked at startup

At registration, before the host is built:

- `Beacon:EncryptionKey` is missing or weak, as in any host.
- User management is off. If the web host runs without it too, say so:

  ```json
  { "Beacon": { "Worker": { "AllowWithoutUserManagement": true } } }
  ```

When the host starts, before any hosted service, and so before your job runner takes a job:

| Found | Result | Event |
|---|---|---|
| None of the stored encrypted values checked (up to 50 connections and 50 settings) can be read | The start fails | |
| Some of them cannot be read | Warning, with counts | 9136 |
| User management is off, and users are stored | Warning | 9136 |
| The approval workflow is off, and changes wait for approval | Warning | 9136 |
| The database cannot be read, or not within 30 seconds | Warning; the worker starts with its own configuration | 9137 |
| Always | Information: the code options in effect, to compare with the web host's | 9135 |

These checks compare the worker with what the database shows. Beacon does not store the web host's options, so a
difference in the other settings above is not found.

## Scheduling from a worker

Subscriptions are scheduled where they are edited, in the web host. A worker whose jobs only run needs no
`IBeaconScheduler`. Without one:

- `AddOrUpdate`, `Remove`, the data-quality members, `EnqueueProjectDocumentation`, `EnqueueAiActorThinkCycle` and
  `EnqueueMcpEval` throw `NotSupportedException` with a message that names the fix.
- Background tasks (the nightly knowledge source sync starts them) and the embedding of written documents run inside the
  job that caused them.

Register your scheduler in the worker too, `options.AddBeaconScheduler<T>()`, when:

- **AI actors follow a subscription.** The subscription's job enqueues the actor's cycle. Without a scheduler the check
  runs and notifies, the cycle does not start, and a Warning is logged.
- **The nightly knowledge source sync runs here**, and each sync should be a job of its own.

## What each job calls

Each call goes in its own DI scope, marked as system work.

| Job | Calls | Needs besides Core |
|---|---|---|
| Subscription run | `IJobService.ExecuteQuery(subscriptionId, ct)` | The data source's connector |
| Data contract evaluation | `IJobService.EvaluateDataContract(contractId, ct)` | The data source's connector |
| Background task | `IBackgroundTaskService.ExecuteAsync(taskId, ct)` | The connectors; `.AddAI()` for think-now, repository scans and documentation |
| Metadata refresh after a connection change | `DatabaseMetadataService.RefreshMetadataAsync(dataSourceId, forceRefresh: true, ct)` | The data source's connector |
| Embedding of written documents | `IImportedDocumentIndexer.RunAsync(projectId, ct)` | `.AddAI()` and an embedding provider |
| Nightly knowledge source sync | `IKnowledgeSourceScheduledSync.RunAsync(ct)` | |
| AI actor think cycle | `AiActorService.ExecuteThinkCycleBackgroundAsync(actorId, subscriptionId, ct)` | `.AddAI()` |
| Project documentation | `IProjectDocumentationService.GenerateDocumentationAsync(projectId, userId, ct)` | `.AddAI()` |
| MCP evaluation run, scheduled evaluations | `IJobService.RunMcpEval(runId, ct)`, `RunScheduledEvals(ct)` | `.AddAI()` and the connectors |
| Learned patterns and signals | `IJobService.AggregateLearnedPatterns(ct)`, `CleanupOldSignals(ct)` | |
| Embedding re-index | `IJobService.ReindexEmbeddings(ct)`, `ReindexDocChunks(ct)` | `.AddAI()` and an embedding provider |
| Audit verification | `ISecurityAuditVerificationService.VerifyNewEventsAsync(ct)` | |
| Retention | `IDataRetentionService.RunAsync(ct)`; `PurgeExpiredAsync(ct)` of `IMcpAuditRetentionService`, `IExecutionLogRetentionService`, `ISecurityAuditRetentionService` | |
| Re-encryption after a key change | `IStoredValueReEncryptionService.ReEncryptAsync(ct)`, `IRecipientSecretEncryptionService.EncryptStoredSecretsAsync(ct)` | |

Schedules, locks and timeouts are on [Background jobs](/integrate/background-jobs/#what-each-job-calls).
