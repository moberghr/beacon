# Project-Specific

> §9.x — Patterns unique to Beacon that aren't obvious from reading the code.

## UI rules

§9.1 **NEVER generate fake / seed / demo data in UI pages.** Pages start empty and populate from real data sources. This applies to dashboards, tables, charts, gauge widgets — everything.

§9.2 **React + Vite + Tailwind is the UI stack.** Blazor / MudBlazor were removed in the Phase 3 cutover. The React app lives at `src/Beacon.UI/web/`, builds into `src/Beacon.UI/wwwroot/`, and is served at the root URL by Kestrel via the `Beacon.UI` Razor Class Library. Tailwind CSS v4 (the `@tailwindcss/vite` plugin, configured in CSS: there is no `tailwind.config`) drives the Beacon design system primitives in `src/components/beacon/`; the `@theme` blocks in `src/index.css` map semantic names (`bg-brand-500`, `bg-surface`, `text-text-muted`, `bg-ok-bg`, …) onto CSS variables defined in the same file's `:root`, and hold Beacon's own radius, shadow, type and breakpoint scales (`rounded-sm` is 6px here, not Tailwind's default). The `hidden` attribute always hides: no utility shows such an element. Helper classes (`.mono`, `.subtle`, `.kbd`, `.tok-prm`, `.tok-ref`) live in the same file's `@layer components`. Use Beacon primitives (`Button`, `Card`, `Pill`, `KPI/KPIGrid`, `Banner`, `Input/Field`, `Seg`, `Kbd`, `Skeleton/SkeletonLines`, `PageHeader`) instead of hand-rolling chrome; a dialog is `src/components/ui/Dialog.tsx`, a table `DataTable` (a native `<table>` takes its classes from `src/components/data/tableStyles.ts`); icons come from `lucide-react`. Every page starts with `PageHeader` (`icon`, `title`, `parent`, `count`, `description`, `status`, `actions`) inside `flex flex-col gap-5 p-7`. House style: sentence case (no uppercase tracked labels, no line above a title), `mono` only for code, SQL, ids and cron, a `Skeleton` while loading (never the text "Loading…"), no decorative motion.

§9.3 **In-app `<Link>` and `navigate()` paths must NOT include `/app/`** — `BrowserRouter` is mounted at `basename="/"` post-cutover. Write `/projects`, not `/app/projects`.

## LLM provider swapping

§9.4 **LLM provider is runtime-swappable.** `LlmProviderManager` holds the active provider; `DelegatingLlmProvider` proxies calls. Provider can change at runtime via admin settings — do NOT bake provider-specific assumptions (model names, token limits, response shape) into handlers. Read provider capabilities through the abstraction: `ILlmProvider.SupportsTools(tier)` says whether the active model takes tools (a wrapper of `ILlmProvider` forwards it, or its callers get the default `false`). Which models do is kept per provider (`OpenAiTools`, `ClaudeTools`, `BedrockTools`); `OpenAiTools` also picks the API of each OpenAI and Azure OpenAI request (Chat Completions, or the Responses API of `OpenAiResponses`, always sent with `store: false`; a caller never sees which); an unknown OpenAI or Bedrock model is reported as taking none, an unknown Claude model or an Azure deployment name that does not say its model as taking them.

## MCP signal/audit

§9.5 **`McpAuditService` records the audit trail on EVERY MCP tool invocation**, including the failure path — never short-circuit it. **`McpSignalService` records learning signals only for the SQL-carrying tools** (`ask`, `query`, `dry_run`), also on the failure path; the catalog tools (`get_context`, `search`, `get_documentation`, `get_query_context`) are audit-only by design. `dry_run` signals are recorded but **excluded from NL pattern mining** in `McpLearningAggregationService` (their "question" is SQL) — keep that filter.

## Stale/legacy

§9.6 _(revised — `Beacon.Web/` was deleted in the Phase 3 cutover. `src/Beacon.UI/` still exists as the Razor Class Library that ships the built React SPA — see §9.2.)_

§9.7 ⚠️ **Result-object legacy.** `BaseResponse` in `src/Beacon.Core/Helpers/Helpers.cs` (returned by `QueryService` and `MigrationService`), `ValidationResult` in `src/Beacon.Core/Adapters/Shared/TemplateValidator.cs`, and `AuthenticationResult` / `AuthorizationResult` in `src/Beacon.Core/Authorization/Providers/*.cs` and `src/Beacon.Core/Authentication/Providers/*.cs` still return result objects. New code throws (`InvalidOperationException` / `BeaconException`) per §2.9. Do not propagate these shapes to new handlers.

## Error handling

§9.8 **Throw `InvalidOperationException` for business-rule violations** (entity not found, duplicate name, invalid state). Throw a `BeaconException` derivative for domain-specific errors. Only an `InvalidOperationException` Beacon's own code throws reaches the caller as a 400 with its message (`BeaconOwnErrors`); a library's is a 500 without it. Do NOT introduce FluentValidation; validate inline in the handler.
