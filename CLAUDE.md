# Beacon — Engineering Standards

This file is always loaded, with `.claude/rules/security.md` (the security core) and `.claude/rules/git-workflow.md`. Every other rule file has `paths:` and loads when you open a file it covers. When you plan or review without opening code, read the rule files of the area first (table below).

## Skill routing

These skills come from the MTK plugin; without it, follow the rules here directly.

| What you need | Skill | When |
|---|---|---|
| Build a feature | `/mtk <feature description>` | New endpoints, tables, handlers, multi-file work |
| Quick fix | `/mtk fix <description>` | Bug fixes, config tweaks, 1–3 file changes |
| Pre-commit check | `/mtk review before commit` | Before every commit — fast security-focused review |

**Decision rule:** start with `/mtk fix`. If scope grows beyond 3 files, switch to `/mtk <feature>`.

## Commands

- **Build:** `dotnet build --property WarningLevel=0`
- **Test:** `dotnet test` (runs both frameworks). One class: `dotnet test --framework net10.0 --filter "FullyQualifiedName~SqlSemanticLinterTests"`
- **Format:** `dotnet format --verbosity quiet` (a hook also formats each `.cs` file you edit)
- **Web**, in `src/Beacon.UI/web`: `npm run dev`, `npm run dev:mock` (no backend), `npm run lint`, `npm test`, `npm run test:e2e`, `npm run codegen`
- **Run API and frontend:** `/run` (`.claude/commands/run.md`)

## Project profile

- **Solution:** `Beacon.slnx`, 24 projects under `src/`; all references point toward `Beacon.Core` (§2.4).
- **Frameworks:** every project builds for `net10.0;net11.0`, and code must compile on both. Package versions live in `Directory.Packages.props`, never in a `.csproj`. After a version or package reference change run `dotnet restore --force-evaluate` and commit the `packages.lock.json` files (§7.8).
- **Composition root:** `Beacon.SampleProject`. It is a **sample only and is never shipped** — no product code belongs in it. Auth middleware and the auth/host DI helpers live in `src/Beacon.Api/Authentication/`.
- **Data layer:** EF Core on PostgreSQL + SQL Server with dual migrations, Dapper for hot paths.
- **Patterns:** CQRS on Warp's in-memory mediator (`Moberg.Warp.Mediator`, §2.1; handler, request and result in one file, `internal sealed class` + primary ctor), `IDbContextFactory<BeaconContext>`, builder-pattern DI, soft delete via `ArchivableBaseEntity`.
- **REST API:** Minimal-API endpoints under `/beacon/api/*`, in `src/Beacon.Api/Endpoints/` (§2.1.1).
- **UI:** React 19 + Vite + Tailwind CSS v4 in `src/Beacon.UI/web/`, served under `/beacon` (§9.2).
- **MCP:** Streamable HTTP at `/beacon/mcp`, behind the Execute-scope policy (§7.5).
- **Background jobs:** Moberg.Warp on PostgreSQL, dashboard at `/warp`, admin-only (§2.15). Warp replaced Hangfire, and its in-memory mediator replaced MediatR.
- **Worker process:** `AddBeaconWorker` registers a process that only runs jobs, without any web step (`architecture.md`, Worker process).
- **Access:** projects are the access boundary; new projects are restricted and the creator becomes ProjectAdmin (§1.13). A host that owns sign-in, or another OpenID Connect provider, can supply the users; both are off by default (`security-external-access.md`).
- **Tests:** NUnit 4 + Moq + FluentAssertions; Vitest and Playwright for the web app (§4.x).

## Critical rules (always apply)

§0.1 **YOU MUST NEVER edit a committed migration file.** Schema changes need a NEW migration in BOTH `Beacon.Core.PostgreSql` AND `Beacon.Core.SqlServer`. (§5.9)

§0.2 **IMPORTANT: NEVER store plaintext connection strings, API keys, or LLM provider keys.** Connection strings encrypted at rest via `Beacon:EncryptionKey`; API keys SHA256-hashed; raw key shown to user once. (§1.1, §1.2, §1.3)

§0.3 **WHEN writing UI pages, DO NOT generate fake / seed / demo data.** Pages start empty and populate from real data sources. (§9.1)

§0.4 **WHEN writing EF tests, DO NOT use `UseInMemoryDatabase`.** Translation tests run against `NpgsqlTestContext` via `ToQueryString()` — no real DB needed. (§4.7)

§0.5 **WHEN writing a `.Select(new ...)` projection, DO NOT add `.Include()`** — EF auto-joins for projection; the `.Include()` is dead code and hurts perf. (§3.8, §5.6)

§0.6 **NEVER trigger, dispatch or publish a release.** A change to the release triggers, permissions or environment needs the user's explicit OK before merge. (§7.3)

A new request handler needs three things: an HTTP endpoint (§2.1.1), a project-access marker (§1.13) and, for non-trivial LINQ, a translation test (§4.6).

## Rule files

All in `.claude/rules/`. The numbers are cited in code comments: never renumber.

| File | Covers | Rules |
|---|---|---|
| `security.md` | Security core; its table lists the 16 `security-*.md` files | §1.x |
| `architecture.md` | Layers, slices, endpoints, DI, Warp jobs | §2.x |
| `background-tasks.md` | Long work a user starts and follows | §2.15 detail |
| `coding-style.md` | LINQ, lambdas, layout (project deltas) | §3.x |
| `testing.md` | NUnit, translation tests, web tests | §4.x |
| `data-layer.md` | EF Core, migrations, Dapper hot paths | §5.x |
| `performance.md` | LLM queue, caches, Kestrel timeouts, Warp limits | §6.x |
| `infrastructure.md` | Hosting, CI, release, frameworks and packages | §7.1–§7.4, §7.6, §7.8 |
| `mcp.md` | MCP route, tools, discovery, audit | §7.5, §7.7, §9.5 |
| `git-workflow.md` | Branches, commits, hooks | §8.x |
| `ui.md` | React app conventions | §9.1–§9.3, §9.6 |
| `project-specific.md` | LLM provider swap, result objects, errors | §9.4, §9.7, §9.8 |

## Read on demand

- `MIGRATIONS.md` — before you add an EF migration.
- `src/Beacon.UI/web/README.md` — the web dev loop, tests and folder layout.
- `tasks/lessons.md` — lessons from past work, long: grep its `## ` headings for your topic. Where it disagrees with a rule file, the rule file wins.
- `.claude/references/dotnet/coding-guidelines.md` — Moberg C# style guide (binding).
- `.claude/references/dotnet/{ef-core-checklist,mediator-slice-patterns,testing-supplement,performance-supplement}.md` — when you work on that topic.
- `.claude/references/architecture-principles.md`, `.claude/references/conventions.md` — descriptive snapshots of 2026-09-08; the rules win.
- `.claude/references/pre-commit-review-list.md` — the review checklist.

<!-- mtk-setup: v7.2.0
     coding-guidelines: moberghr/coding-guidelines@4043387ca2c70ed0cd76e005861f5c471908c3bb
     generated: 2026-05-04T00:00:00Z -->

<!-- mtk-stamp
audited-against: bece471c091130f4332baec7296b48e99471bb9c
audited-at: 2026-09-08T09:59:48Z
mtk-version: 7.35.0
-->
