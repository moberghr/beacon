---
paths:
  - "src/Beacon.MCP/**"
  - "src/Beacon.Core/{Mcp,SavedQueries,HostEndpoints}/**"
  - "src/Beacon.Core/Handlers/{Mcp*,HostTools}/**"
  - "src/Beacon.AI/Services/{Mcp,Learning}/**"
  - "src/Beacon.Api/Authentication/{LoginForm,FirstRunSetup}*.cs"
  - "src/Beacon.Gateway/**"
  - "src/Beacon.Tests/Unit/{HostEndpoints,SavedQueryTools,McpOverview}/**"
---

# MCP server

> §7.5, §7.7, §9.5 — the MCP route, its tools, discovery, audit. Loads when you open MCP, saved-query or host-endpoint code.
> SQL a tool runs: §1.5 (`security-sql-gate.md`). Text a tool returns: §1.17 (`security-prompts-grounding.md`). Caller mapping: §1.13 (`security-external-access.md`).

## Route and scope

§7.5 **MCP server:** Streamable HTTP transport, mounted at `/beacon/mcp` via `ModelContextProtocol.AspNetCore`. Wired with `app.MapBeaconMcp()` (in `Beacon.MCP`), which maps `/beacon/mcp` with the Execute-scope policy — the Execute scope is load-bearing (§1.4: `ask`/`query` execute SQL, so a Read-scoped API key must not reach MCP).
- Inside the MCP layer `McpScopeMessageFilter` (incoming message filter: every request but `initialize`/`ping`/`tools/call`) and `McpScopeCallToolFilter` (registered first; audits the refusal) refuse scoped callers without Execute and unauthenticated HTTP callers, so a host mapping the route with a weaker policy still fails closed. A request the message filter refuses for the caller's scope is recorded as the `auth.mcp_request_refused` security event (reason and method as fixed codes; one per caller, reason and method code in 10 minutes, at most 120 events, per process: `McpScopeRefusalAuditLimiter`); a refused tool call stays a row of the MCP audit, and a request refused for the document audience keeps its own `access.document_audience_refused` event, never both.
- Do not move the route, map it with `MapMcp(...)` and bare `RequireAuthorization()`, or remove the auth requirement or the filters.
- `MapBeaconMcp()` also applies `McpCredentialPolicy` (an API key or a bearer token Beacon mapped; a signed-in browser session gets 403) and the `Beacon:RateLimits:Mcp` limit per caller (429 with `Retry-After`).

## Tools

**8 built-in tools**, no resources: `get_context`, `ask`, `query`, `get_query_context`, `dry_run`, `search`, `get_documentation`, `feedback`.

Optionally, a host adds **host endpoint tools** with `AddHostEndpointTools` (`src/Beacon.MCP/HostEndpoints/`): endpoints marked `[BeaconTool(..., ReadOnly = true)]` / `.WithBeaconTool(...)` become `api_<name>` tools:
- a read-only tool on another verb than GET/HEAD warned at startup, and hidden only with `AllowReadOnlyPost = false`;
- route values checked against the route's constraints;
- calls capped by `MaxConcurrentCallsPerCaller`/`MaxConcurrentCalls`, a timed-out call counting until its endpoint ends;
- `ReadOnly = false` write tools only with `HostEndpointToolOptions.AllowWriteTools`: `readOnlyHint=false`, user callers only, audited as `api_<name>:write`;
- or `search_api` + `call_api` above `NamedToolLimit`;
- served through the SDK's list/call-tool handlers, only to mapped Entra callers of the configured project that the evaluator lets read it,
- dispatched in-process through the endpoint's own pipeline as the `IMcpHostPrincipalFactory` principal;
- the host's request pipeline does not run; only middleware named with `HostEndpointToolOptions.UseMiddleware<T>()`/`Use(...)`, after Beacon's authorization check and outside the `IHostEndpointDispatchMiddleware` chain, with headers from `AddRequestHeader`; `HostEndpointPipelineCall` refuses a call whose principal, claims, request services or endpoint a middleware changed;
- a user caller's host claims come only from the opt-in `Beacon:Mcp:Callers:Users:HostClaimMappings`, per Entra app role or group; nothing of the token is copied.

Always on: **saved-query tools** (`src/Beacon.MCP/SavedQueries/`, model + read-only executor in `src/Beacon.Core/SavedQueries/`):
- a query a SecurityAdmin (or an Admin) who can read it exposes via `PUT /beacon/api/queries/{id}/mcp-tool` becomes `q_<McpToolName>` (or `search_saved_queries` + `run_saved_query` above `SavedQueryTools.NamedToolLimit`, default 25),
- runnable ONLY while its active version has an Approved approval request (`SavedQueryRunnableVersion`; executes the version's `StepsJson` snapshot),
- visible only in the caller's projects where the project access evaluator allows `Run` and that contain every data source the version reads (re-checked by the executor right before its SQL),
- executed through `ISqlExecutionGate` + `ExecuteReadOnlyQueryAsync` with arguments as DB parameters,
- audited as `q_<name>` and audit-only (no `McpSignalService` signals).

Project resolution is stateless (no session cache): the MCP request filters fill the caller's projects from `IProjectAccessEvaluator` on every call.

## Discovery

§7.7 **MCP discovery documents** are mapped by `app.MapMcpDiscovery()` and are anonymous BY DESIGN: `/.well-known/oauth-protected-resource`, its `/beacon/mcp` path-inserted variant, and `/.well-known/mcp/server-card.json`.
- `Beacon.Core.Mcp.McpDiscoveryPaths.AnonymousDiscoveryPaths` is the single source of truth — the routes are mapped from it (`.AllowAnonymous()`, which `LoginFormAuthMiddleware` honours only at the exact, Ordinal path) and `FirstRunSetupMiddleware` derives its allow-list from it.
- It lives in Core (not MCP) because the middlewares ship in `Beacon.Api`, and Api must not reference the sibling `Beacon.MCP` (§2.4); `McpDiscoveryEndpoints.AnonymousDiscoveryPaths` and `McpDiscoveryDocuments`' path constants are forwarding aliases — do NOT re-declare these paths anywhere.
- NEVER allow-list `/.well-known` as a prefix; match those exact paths only.
- The anonymous server card names the major version only (`McpDiscoveryDocuments.CardVersion`); the exact build version reaches authenticated clients at `initialize`.
- Set `Beacon:PublicBaseUrl` in any proxied deployment, or the documents reflect the client-controlled Host header (the host logs a startup warning when it is unset).

## Signals and audit

§9.5 **`McpAuditService` records the audit trail on EVERY MCP tool invocation**, including the failure path — never short-circuit it.
- **`McpSignalService` records learning signals only for the SQL-carrying tools** (`ask`, `query`, `dry_run`), also on the failure path; the catalog tools (`get_context`, `search`, `get_documentation`, `get_query_context`) are audit-only by design.
- `dry_run` signals are recorded but **excluded from NL pattern mining** in `McpLearningAggregationService` (their "question" is SQL) — keep that filter.
