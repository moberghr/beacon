# Architecture

> §2.x — Layers, slices, DI, patterns. Loaded automatically by Claude Code.

## CQRS via MediatR

§2.1 **Every UI action goes through `IMediator.Send()`.** Query/command records and handlers live in `src/Beacon.Core/Handlers/` and `src/Beacon.AI/Handlers/`. Each project registers its own assembly via `services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(...))`.

§2.1.1 **One MediatR handler = one HTTP endpoint.** Every `IRequest` / `IRequest<TResult>` must be reachable via `/beacon/api/*` exposed in `src/Beacon.SampleProject/Endpoints/{Area}Endpoints.cs`. Endpoints stay thin — accept path/body, call `mediator.Send(...)`, return the result. CI's `OpenApiContractTests.EveryMediatRHandlerIsExposedViaHttp` enforces this.

§2.2 **Handler file convention — one slice per file.** The handler class, request record, and result record all live in the same file. Handler is `internal sealed class` using primary-constructor injection.

```csharp
internal sealed class CreateQueryFolderHandler(IDbContextFactory<BeaconContext> contextFactory)
    : IRequestHandler<CreateQueryFolderCommand, CreateQueryFolderResult>
{
    public async Task<CreateQueryFolderResult> Handle(CreateQueryFolderCommand request, CancellationToken cancellationToken)
    { ... }
}

public record CreateQueryFolderCommand(...) : IRequest<CreateQueryFolderResult>;
public record CreateQueryFolderResult(...);
```

§2.3 **Naming:** `{Action}{Domain}Command` / `{Action}{Domain}Query` / `{Action}{Domain}Result`.

## Layer rules

§2.4 **All references point toward `Beacon.Core`.** Sibling projects never reference each other horizontally.

```
SampleProject (Host) → Gateway, AI, MCP, Core, Core.PostgreSql/SqlServer, Connector.*
AI                   → Core
AI.Embeddings.Onnx   → AI
AI.Bedrock           → AI
MCP                  → Core, AI
Connector.*          → Core
Core.PostgreSql/Sql  → Core
Gateway              → Api, MCP, AI, UI, Core   (composition package: AddBeaconMcpGateway, and the host chain's UseBeaconPipeline / MapBeacon; only hosts reference it)
```

§2.5 _(revised — `Beacon.Web` was deleted in the Phase 3 cutover. `Beacon.UI` remains, but as a Razor Class Library: the React app lives at `src/Beacon.UI/web/`, builds into `src/Beacon.UI/wwwroot/`, and is served at root `/`. The host is `Beacon.SampleProject`.)_

## What this codebase deliberately does NOT use

§2.6 **No repository pattern.** Handlers and services access `BeaconContext` directly via `IDbContextFactory<BeaconContext>`.

§2.7 **No domain events / MediatR notifications.** Cross-concern communication is direct service calls.

§2.8 **No AutoMapper / Mapster.** All mapping is manual via `.Select()` or inline property assignment.

§2.9 **No Result pattern in new code.** Throw `InvalidOperationException` for business-rule violations; throw `BeaconException` (or a derivative) for domain-specific errors. ⚠️ **Inconsistency:** older code still returns result objects instead of throwing: `BaseResponse` (`Success` / `Message`, `src/Beacon.Core/Helpers/Helpers.cs`, returned by `QueryService` and `MigrationService`), `ValidationResult` in `src/Beacon.Core/Adapters/Shared/TemplateValidator.cs`, and `AuthenticationResult` / `AuthorizationResult` in the auth providers (`src/Beacon.Core/Authorization/Providers/*`, `src/Beacon.Core/Authentication/Providers/*`) — leave existing code alone, but do NOT propagate the pattern to new handlers.

## DI conventions

§2.10 **Builder pattern for stack registration.** `BeaconBuilder` enables fluent chaining. Connectors register via `Add{Engine}Connector()` extension methods on `BeaconBuilder`. Do not bypass with raw `services.Add*` for connector wiring.

§2.11 **Connector/Provider pattern.** Data sources implement `IDataSourceProvider` and register with `ConnectorRegistry`. See `src/Beacon.Connector.PostgreSql/ServiceCollectionExtensions.cs` for the canonical example.

§2.12 **DI registration per project.** Each project has `ServiceConfiguration.cs` (Core, AI, MCP) or `ServiceCollectionExtensions.cs` (Connectors, DB providers). NEVER register services inline in `Program.cs`.

§2.13 **DI lifetimes:** Singletons for configuration / provider managers. Scoped for handlers (MediatR default) and user context. Transient for service classes (`TryAddTransient` is the standard in `Beacon.AI`). Use `TryAdd*` so the host can override.

## Soft delete

§2.14 **`ArchivableBaseEntity` gets a global `HasQueryFilter(x => x.ArchivedTime == null)` filter.** Call `.Archive()` instead of deleting. Use `.IgnoreQueryFilters()` ONLY when explicitly working with archived data.

## Background work

§2.15 **All recurring / scheduled / background work uses Moberg.Warp** (`AddWarpServer<WarpDbContext>`), backed by PostgreSQL. Warp owns its own dedicated `WarpDbContext` (the `warp` schema in `src/Beacon.SampleProject/Warp/`) — kept separate from `BeaconContext` so Warp's model customizer + interceptors never touch Beacon's abstract/factory-based context. Fire-and-forget and recurring work is enqueued through the `IBeaconScheduler` abstraction (impl `BeaconScheduler` in the host, on `IPublisher` / `IRecurringJobPublisher`); one Warp `IJob` + `IJobHandler<T>` per operation lives in `src/Beacon.SampleProject/Warp/Jobs/`. Static recurring jobs are registered in `Program.cs`. Long work a user starts and follows (a forced metadata refresh and an AI actor's think-now today, `BackgroundTaskKind.MetadataRefresh` / `AiActorThink`; migration runs, scans and documentation generation are meant to follow) goes through the shared background-task helper in `src/Beacon.Core/BackgroundTasks/`: the handler calls `IBackgroundTaskService.StartAsync(kind, subjectId, auditEvent)` (records a queued `BackgroundTask` row with the start's security event in one save, before the hand-over; one queued or running per kind and subject, unique filtered index; refused → null → 429; a queued row without a job id is given up after 5 minutes, any unfinished one past its kind's limit, on the next start or status read) and returns its ticket as `202`; the host runs it through `IBeaconScheduler.EnqueueBackgroundTask(taskId, notifyUserId)` (one `RunBackgroundTaskJob`; `null` from a host without it runs the task in the request); the job runs as the user who started it (`IRunAsScope`, set by the service from `RequestedByUserId`; a gone user → `Skipped`/`forbidden`; no stored requester → the job's system scope) and the kind's `IBackgroundTaskExecutor` re-checks that user's access with `IExecutionAccessCheck` right before the work (refused → `BackgroundTaskOutcome.Skipped`, recorded as `Skipped`, the job does not fail); state is read through a route of the resource it works on that runs that resource's project check, and `JobStatusChanged` reaches the starter (`notifyUserId` = `BeaconHubUserId.Of(principal)`, the same resolver as `HubUserIdProvider`: the session's external id, none for API keys and MCP callers). A new kind adds an enum value, an executor and its start/status routes — no new scheduler member or Warp job. **Embedding of written imported documents** is no such task (nobody starts or follows it): after its commit a write marks the project (`Project.DocumentIndexingQueuedTime`, a conditional update; a mark older than 10 minutes counts as lost) and only the write that set the mark calls `IBeaconScheduler.EnqueueDocumentIndexing(projectId)` (`ImportedDocumentIndexing.AfterWriteAsync`); the job (`IndexImportedDocumentsJob`, a mutex key per project in Wait mode, never Skip) clears the mark BEFORE it reads what is pending, so no write is missed. A scheduler whose `IndexesDocumentsInBackground` is false (the default), or a hand-over that fails, embeds in the request. A document's state (`DocumentIndexingState`) is derived from its chunks and vectors, never stored. Do NOT use `BackgroundService` or `IHostedService` directly — use Warp. (Hangfire was removed; MediatR stays for in-memory `IRequest`/`Send`.)
