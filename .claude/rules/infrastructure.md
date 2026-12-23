---
paths:
  - ".github/**"
  - "Directory.*.props"
  - "nuget.config"
  - "src/**/*.csproj"
  - "src/Beacon.SampleProject/**"
  - "src/Beacon.SampleGateway/**"
  - "src/Beacon.Gateway/**"
---

# Infrastructure

> §7.x — Hosting, CI, deployment. Loads when you open a workflow, a build file or a host. MCP is in `mcp.md`.

§7.1 **Hosting:** ASP.NET Core self-hosted (Kestrel) serving the React SPA under `/beacon` via the `Beacon.UI` Razor Class Library (Blazor/MudBlazor were removed in the Phase 3 cutover). No containerization is configured today — there is no `Dockerfile` in the repo.

§7.2 **CI/CD:** GitHub Actions.
- `.github/workflows/ci.yml` builds and tests every pull request and every push to `main` (read-only token, no secrets, one run per ref; same .NET/Node 26/npm 11.20.0 commands as the release (the Node major is also in `.node-version` and the web `package.json` `engines`),
- plus the web `npm ci && npm run lint && npm test` (Oxlint with type-aware rules, `.oxlintrc.json`);
- a check that `src/api/generated/beacon-api.ts` is what `npm run codegen` writes from `web/openapi.json`,
- and `OpenApiSnapshotTests` against a throwaway Postgres service container (image pinned by digest, no password, that step only: `BEACON_REQUIRE_HOST_TESTS` makes a host that cannot start a failure, the other host tests still run without a database);
- a browser job (`e2e`: `npm run test:e2e`, Playwright on Chromium against the app's mock API — native dialogs, layout at three widths, axe WCAG A/AA checks in both themes; no backend, no secret; its report is uploaded as an artifact);
- a pack check, a secret scan of the added commits with the allow-list in `.gitleaks.toml`, and a dependency audit that fails on a High or Critical advisory).
- `.github/workflows/codeql.yml` runs code scanning (C# and TypeScript, `build-mode: none`) on pull requests, pushes to `main` and weekly; its only write permission is `security-events`.
- `.github/workflows/w-build.yml` releases on a published release or a manual dispatch from `main`, in two jobs: `build` (`contents: read`; inputs reach scripts through `env:`, never `${{ }}` inside `run`; the version must match `^[0-9]+(\.[0-9]+){2,3}(-[0-9A-Za-z.-]+)?$` — tags look like `4.5.0.3`, no `v`; the released commit must be an ancestor of `origin/main`; locked restore → build → test → pack → upload the packages)
- and `publish` (`needs: build`, `environment: nuget-release`, the ONLY job with `id-token: write`; no checkout, no npm: download the packages, NuGet login, push).
- Every action in every workflow is pinned to a full commit SHA with its version in a comment — never a tag or branch.

§7.3 **NuGet publishing:** Projects with `<IsPackable>true</IsPackable>` are pushed to NuGet on release. Do not flip `IsPackable` without coordinating with the release process.
- Publishing is trusted publishing (OIDC, short-lived key, `--skip-duplicate`), and the nuget.org policy binds the workflow file name — keep `w-build.yml`.
- A push waits for approval in the `nuget-release` environment (its reviewers and deployment rules are repository settings).
- Any change to the release triggers, permissions or environment needs the user's explicit OK before merge, and nothing an agent runs may trigger, dispatch or publish a release.

§7.4 **Background jobs:** Moberg.Warp backed by PostgreSQL (dedicated `WarpDbContext`, `warp` schema). Dashboard mounts at `/warp` as routed endpoints (`Moberg.Warp.Dashboard`, `MapWarpDashboard`), admin-only: the sample's `MapGuardedWarpDashboard` puts Beacon's Admin policy (`BeaconApiEndpoints.AdminPolicyName`) on every endpoint the dashboard maps (page, assets, API, hub). `LoginFormAuthMiddleware` leaves the `/warp` prefix (exact case) to that policy. Warp replaced Hangfire.

§7.5 and §7.7 (MCP server, discovery documents) are in `mcp.md`.

§7.6 **Composition root** is `Beacon.SampleProject` (yes, the name is historical). All cross-project DI registration, configuration loading, and Warp setup (`AddDbContext<WarpDbContext>` + `AddWarpServer` + `MapGuardedWarpDashboard`) live in `src/Beacon.SampleProject/Program.cs`. It calls, in order, `ConfigureBeaconTimeouts()`, `UseBeaconSecurityHeaders()`, `UseBeaconPipeline()`, `MapBeaconOpenApi()`, `MapBeacon()` and `MapGuardedWarpDashboard("/warp")`; `MapBeacon()` (`Beacon.Gateway`) maps the REST API, sign-in, setup, MCP, discovery and the UI. Beside `Program.cs` the sample keeps only its `Warp/` wiring (`WarpDashboardSetup` maps the dashboard under Beacon's Admin policy) and `Services/Sample*`. `Beacon.SampleGateway` is the sample of the gateway mode.

§7.8 **Target frameworks and packages.** Every project builds for `net10.0;net11.0` (`BeaconTargetFrameworks` in `Directory.Build.props`), one package carrying both builds. A `net10.0` build uses EF Core 10 / ASP.NET Core 10 / Npgsql 10, a `net11.0` build EF Core 11 / ASP.NET Core 11 / Npgsql 11 / Microsoft.OpenApi 3: those versions sit in two framework-conditional groups in `Directory.Packages.props` and move together.
- Code must compile on both; use `#if NET11_0_OR_GREATER` only where an API differs.
- Building needs the .NET 11 SDK, running the tests both runtimes.
- Package versions are centrally managed in `Directory.Packages.props` — add/bump versions there, never in a `.csproj`.
- Every project commits a `packages.lock.json` (`RestorePackagesWithLockFile`); CI restores in locked mode, so after any version bump or package reference change run `dotnet restore --force-evaluate` and commit the regenerated lock files.
- Only nuget.org is a package source (`nuget.config` source mapping).
