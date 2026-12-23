---
paths:
  - "src/**/*.cs"
  - "src/**/*.csproj"
---

# Architecture

> §2.x — Layers, slices, DI, patterns. Loads when you open C# code or a project file under `src/`.

## CQRS via MediatR

§2.1 **Every UI action goes through `IMediator.Send()`.** Query/command records and handlers live in `src/Beacon.Core/Handlers/` and `src/Beacon.AI/Handlers/`. Each project registers its own assembly via `services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(...))`.

§2.1.1 **One MediatR handler = one HTTP endpoint.** Every `IRequest` / `IRequest<TResult>` must be reachable via `/beacon/api/*` exposed in `src/Beacon.Api/Endpoints/{Area}Endpoints.cs`. Endpoints stay thin — accept path/body, call `mediator.Send(...)`, return the result. `OpenApiContractTests.EveryMediatRHandlerIsExposedViaHttp` checks this, but only where the host can start: without a database it is inconclusive, so do not rely on a green run alone.
- One file per area; the host wires them with `app.MapBeaconApi()` (`MapBeacon()` calls it). The OpenAPI document is at `/openapi/v1.json`; its committed copy is `src/Beacon.UI/web/openapi.json` (`npm run codegen`, `ui.md`).
- Group-level auth is the `BeaconApi` policy; an endpoint opts out with `.AllowAnonymous()`. An anonymous call to an authenticated endpoint gets an RFC 7807 JSON 401.
- The SignalR hub is at `/beacon/api/hub` (`JobStatusChanged`, `ApprovalUpdated`, scoped to `Clients.User`).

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

§2.4 **All references point toward `Beacon.Core`.** Connectors, database providers and `Beacon.Api` never reference each other; the few projects above them are listed here.

```
SampleProject (Host) → every project below except Testing and Doctor
SampleGateway (Host) → Gateway, Core.PostgreSql
AI                   → Core
AI.Embeddings.Onnx   → AI
AI.Bedrock           → AI
MCP                  → Core, AI
Connector.*          → Core
Core.PostgreSql/Sql  → Core
Gateway              → Api, MCP, AI, UI, Core   (composition package: AddBeaconMcpGateway, and the host chain's UseBeaconPipeline / MapBeacon; only hosts and Testing reference it)
Api                  → Core
Testing              → Gateway
UI, Doctor           → no project
```

§2.5 _(revised — `Beacon.Web` was deleted in the Phase 3 cutover. `Beacon.UI` remains, but as a Razor Class Library: the React app lives at `src/Beacon.UI/web/`, builds into `src/Beacon.UI/wwwroot/beacon/`, and is served under `/beacon` (§9.2, `ui.md`). The host is `Beacon.SampleProject`.)_

## What this codebase deliberately does NOT use

§2.6 **No repository pattern.** Handlers and services access `BeaconContext` directly via `IDbContextFactory<BeaconContext>`.

§2.7 **No domain events / MediatR notifications.** Cross-concern communication is direct service calls.

§2.8 **No AutoMapper / Mapster.** All mapping is manual via `.Select()` or inline property assignment.

§2.9 **No Result pattern in new code.** Throw `InvalidOperationException` for business-rule violations; throw `BeaconException` (or a derivative) for domain-specific errors. ⚠️ **Inconsistency:** older code still returns result objects instead of throwing: `BaseResponse` (`Success` / `Message`, `src/Beacon.Core/Helpers/Helpers.cs`, returned by `QueryService`, `MigrationService`, `DataSourceService`, `RecipientService`, `SubscriptionService` and `UserManagementService`), `ValidationResult` in `src/Beacon.Core/Adapters/Shared/TemplateValidator.cs`, and `AuthenticationResult` / `AuthorizationResult` in the auth providers (`src/Beacon.Core/Authorization/Providers/*`, `src/Beacon.Core/Authentication/Providers/*`) — leave existing code alone, but do NOT propagate the pattern to new handlers.

## DI conventions

§2.10 **Builder pattern for stack registration.** `BeaconBuilder` enables fluent chaining. Connectors register via `Add{Engine}Connector()` extension methods on `BeaconBuilder`. Do not bypass with raw `services.Add*` for connector wiring.

§2.11 **Connector/Provider pattern.** Data sources implement `IDataSourceProvider` and register with `ConnectorRegistry`. See `src/Beacon.Connector.PostgreSql/ServiceCollectionExtensions.cs` for the canonical example.

§2.12 **DI registration per project.** Each project has `ServiceConfiguration.cs` (Core, AI, MCP) or `ServiceCollectionExtensions.cs` (Connectors, DB providers). NEVER register services inline in `Program.cs`.

§2.13 **DI lifetimes:** Singletons for configuration / provider managers. Scoped for handlers (MediatR default) and user context. Transient for service classes (`TryAddTransient` is the standard in `Beacon.AI`). Use `TryAdd*` so the host can override.

## Soft delete

§2.14 **`ArchivableBaseEntity` gets a global `HasQueryFilter(x => x.ArchivedTime == null)` filter.** Call `.Archive()` instead of deleting. Use `.IgnoreQueryFilters()` ONLY when explicitly working with archived data.

## Background work

§2.15 **All recurring / scheduled / background work uses Moberg.Warp** (`AddWarpServer<WarpDbContext>`), backed by PostgreSQL.
- Warp owns its own dedicated `WarpDbContext` (the `warp` schema in `src/Beacon.SampleProject/Warp/`) — kept separate from `BeaconContext` so Warp's model customizer + interceptors never touch Beacon's abstract/factory-based context.
- Fire-and-forget and recurring work is enqueued through the `IBeaconScheduler` abstraction (impl `BeaconScheduler` in the host, on `IPublisher` / `IRecurringJobPublisher`); one Warp `IJob` + `IJobHandler<T>` per operation lives in `src/Beacon.SampleProject/Warp/Jobs/`. Static recurring jobs are registered in `Program.cs`.
- Do NOT use `BackgroundService` or `IHostedService` directly — use Warp. (Hangfire was removed; MediatR stays for in-memory `IRequest`/`Send`.)
- Long work a user starts and follows goes through `IBackgroundTaskService`: read `background-tasks.md` before you add a kind.
