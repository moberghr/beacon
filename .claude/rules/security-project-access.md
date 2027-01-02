---
paths:
  - "src/Beacon.{Core,AI}/Handlers/**"
  - "src/Beacon.Core/Authorization/**"
  - "src/Beacon.Core/{BackgroundTasks,Worker}/**"
  - "src/Beacon.Core/KnowledgeSources/*ScheduledSync.cs"
  - "src/Beacon.AI/Services/Ai/AiActor/**"
  - "src/Beacon.MCP/{Tools,Services,SavedQueries,HostEndpoints}/**"
  - "src/Beacon.Core/SavedQueries/**"
  - "src/Beacon.Core/HostDocs/ProjectBriefService.cs"
  - "src/Beacon.Core/Notifications/StoredRunAccess.cs"
  - "src/Beacon.SampleProject/Warp/**"
  - "src/Beacon.Tests/Unit/{ProjectAuthorization,Authorization}/**"
---

# Project access in handlers, jobs and MCP

> §1.13 in detail — who may reach which project. Loads when you open a handler, a background task, a job or an MCP tool.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.
> Functional roles, sign-in control and the Admin grant: `security-users-roles.md`. Identity-provider mappings: `security-external-access.md`.

## §1.13 How the evaluator decides

- `IProjectAccessEvaluator` (Core, `TryAdd`) decides per `ProjectAction` from Admin (live roles), `ProjectMember` rows (`RequiresMembership` projects), open projects, API-key/MCP project lists and `Beacon:Authorization:RequireProjectMembership`; data sources follow their projects (`OpenWhenUnlinked` for pre-existing unlinked sources).
- Core never reads `HttpContext`: it takes the request's caller from `IBeaconRequestPrincipal` (Core's default serves no request; Beacon.Api and Beacon.MCP replace only that default with the shared `src/Shared/Http/HttpContextRequestPrincipal.cs`; an Api startup check refuses to serve Beacon's endpoints over the default).

## §1.13 Requests and refusals

- Every mediator request is exactly one of: `IProjectAuthorizedRequest` (its `ProjectChecks` name every id it addresses and the `ProjectAction`; `ProjectAuthorizationBehavior` answers 404 unreadable / 403 denied before the handler), `IProjectFilteredRequest` (filters in SQL through `ProjectSet` / `ProjectAccessQueryableExtensions`, never in memory after paging), or `[ProjectScopeExempt("reason")]`, gated by the policy it names.
- A resource that reads several data sources is reachable only through one project that holds all of them; a query without steps only by its owner (`Query.OwnerUserId`) and Admins, and an empty source set never counts as open.
- Refuse with `BeaconForbiddenException` (403) / `BeaconNotFoundException` (404) through `AccessRefusal` / `ProjectAccessGuard` (ids-only security events) — never `UnauthorizedAccessException`, which the API does not map.
- API keys never carry the Admin bypass and are capped by the lower of their scope and their owner's global role;
  - an embed grant or token (`BeaconPrincipalKind.Embed`, `Beacon:Embed`, off by default) acts for the grant's creator in the grant's one project, Read and Run only, at most a Viewer, through the creator's memberships and never with the Admin bypass or the openly reachable sources, and a grant is created only when that scope may Run its project;
  - a session without a stored user gets nothing while user management is on.

## §1.13 Off-request and scheduled work

- Off-request code gets the system scope only in a scope marked through `ISystemWorkScope` (a job host marks each job's scope); an unmarked scope without a request gets nothing (fail closed) and logs a warning, so every new off-request entry point marks its scope first; a path that must never run as the system (the playground) refuses explicitly.
- Scheduled work done for a user (subscription runs, contract evaluations, AI actor background cycles) runs as its recorded owner: the job entry point sets `IRunAsScope` before anything resolves the scope's caller, and `IExecutionAccessCheck` re-checks the exact data sources right before any SQL or LLM call; a refused run is recorded as skipped, never run as the system.

## §1.13 MCP, membership and names

- MCP takes the caller's projects from the evaluator on every call (`ProjectContextFactory.PopulateAsync`, run by the MCP request filters); a null or empty project list denies, and access that could not be determined (`AccessUndetermined`) answers a retry message and fails `tools/list`, never a shorter list.
- New projects are restricted; the creator becomes ProjectAdmin (open only when Beacon cannot manage membership for the creator, logged as `ProjectCreatedOpen`).
- Check-then-write rules on memberships and links run in a serializable transaction and map serialization conflicts to 409.
- Users are named to other users by display name or "User {id}" (`UserLabel`), never by user name, e-mail or external id.
