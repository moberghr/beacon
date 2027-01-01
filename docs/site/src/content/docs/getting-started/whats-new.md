---
title: What's new in Beacon 5.0
description: "Beacon 5.0 makes Beacon the MCP gateway of your own ASP.NET Core application, adds test and verification tooling, moves LLM providers into packages and slims the dependency graph. What is new, and the checklist for upgrading from 4.x."
---

Beacon 5.0 was released on 21 October 2026 (NuGet version `5.0.0`). Its headline is the **MCP gateway**: one package
that turns your own ASP.NET Core application into an MCP server, so Claude and other AI clients act as your signed-in
users through your own endpoints. Around it come test and verification tooling, a Claude Code plugin, LLM providers as
packages, and a lighter dependency graph.

:::tip[Upgrading with a coding agent?]
```text wrap
Upgrade this application from Beacon 4.x to 5.0.
Read https://moberghr.github.io/beacon/getting-started/whats-new.md, check this repository against every item under
"Upgrade from 4.x", apply the ones that apply, and tell me which ones did not apply and why.
Build and run the tests after the change.
```
:::

## Highlights

### MCP gateway for your own application

`Moberg.Beacon.Gateway` embeds Beacon as the MCP server of an existing application. People connect Claude to
`https://your-app/beacon/mcp` and sign in with Microsoft Entra. A tool call then runs one of your endpoints as that
person, through your own authorization, and Beacon audits it. Your Markdown documents can ground the answers.
There are no data sources and no SQL. Read-only enforcement is pinned, and so is no content retention unless you set
`RetainToolContent`. `/beacon/mcp` answers 401/403 itself and never redirects to your sign-in.

```csharp
builder.Services.AddBeaconMcpGateway(builder.Configuration, x =>
{
    x.ProjectName = "app";
    x.Database(db => db.UsePostgreSql());
    x.Entra(builder.Configuration.GetSection("AzureAd"));
    x.Users<AppMcpUsers>();                   // your IMcpHostUserResolver: who a token is
});
// …
app.UseBeaconMcpGateway();
app.MapBeaconMcpGateway();
```

An optional admin UI serves the MCP audit, the settings and your documents at `/beacon` to holders of one of your own
authorization policies, signed in through your own sign-in. → [MCP gateway for your application](/mcp/gateway/)

### Endpoint tools, ready for real applications

- `[BeaconTool]` works on handler classes whose framework copies class attributes into the endpoint, such as a Moberg
  Warp handler. On an MVC controller class it fails at startup and tells you to put the attribute on the action.
- `BindFromCaller("userId", "app_user_id")` fills the person's own id from the caller and removes the argument from the
  tool's schema. An agent cannot pass someone else's id.
- Tool calls run your `IExceptionHandler`s, so a refusal reaches the agent as your own problem details.
- `httpContext.User.IsBeaconMcpCall()` tells you a request is an agent's. You can then hold agents to less than the
  browser.
- `AddBeaconMcp(x => …)` chooses the built-in tools, turns saved-query tools off and replaces the server instructions.

→ [Host endpoint tools](/mcp/host-endpoint-tools/), recipe: [Expose an endpoint as a tool](/cookbooks/endpoint-as-tool/)

### Test it and verify it

- **`Moberg.Beacon.Testing`** has Entra-shaped test tokens, an in-memory user resolver and a real MCP client over your
  test server (`McpTestTokens`, `McpTestUsers`, `McpTestClient`). Your tests then go through the bearer middleware,
  the caller mapping, the MCP filters, the audit and your endpoint's own authorization.
- **`beacon-doctor`** (`dotnet tool install -g Moberg.Beacon.Doctor`) checks a deployed endpoint the way an MCP client
  sees it: the 401 challenge, the protected-resource metadata, the authorization server, PKCE and `offline_access`.
  With `--token` it also runs `initialize` and `tools/list`. It prints PASS/WARN/FAIL lines and exits non-zero on a
  failure.
- `src/Beacon.SampleGateway` in the repository is a reference gateway host.

### Built for coding agents

- A **Claude Code plugin** ships in the repository: `/plugin marketplace add moberghr/beacon`, then
  `/plugin install beacon@moberg-beacon`. → [Build with AI](/getting-started/with-ai/)
- **Cookbooks**: recipes that run start to finish, each with a prompt you can hand to your agent. → [Cookbooks](/cookbooks/)
- New one-file bundles: `llms-mcp.txt`, `llms-cookbooks.txt` and `llms-gateway.txt`, next to `llms-integrate.txt` and
  `llms-full.txt`.

### LLM providers as packages

`AddBeaconAI` registers OpenAI, Azure OpenAI and Anthropic (Claude). **AWS Bedrock moved to its own package**,
`Moberg.Beacon.AI.Bedrock`, which you activate with `AddBeaconBedrock()`, so `Moberg.Beacon.AI` no longer depends on
the AWS SDK. The admin settings page lists only the providers you installed
(`GET /beacon/api/admin-settings/llm-providers`). A configured provider that is not installed leaves AI without a
provider: the host logs a warning, and AI calls fail with a message that names the package to add.

**Local embeddings moved to their own package too**: `Moberg.Beacon.AI.Embeddings.Onnx`, activated with
`AddBeaconOnnxEmbeddings()`. Without it, retrieval is keyword-based and `Moberg.Beacon.AI` carries no ONNX runtime.

### Migration writers in the connectors, and a lighter build

Data-migration writes moved out of `Moberg.Beacon.Core` into the destination's connector, behind
`IMigrationBulkWriter`. PostgreSQL writes with binary `COPY`, SQL Server with `SqlBulkCopy` and `MERGE`, MySQL with
multi-row parameterised inserts, Upsert with `ON DUPLICATE KEY UPDATE`, and Truncate-Load. Every write, the clear and
the primary key lookup run on the run's one connection and transaction, so a run is all-or-nothing on PostgreSQL and
SQL Server, and an Insert or Upsert run is all-or-nothing on MySQL InnoDB. The exception is a MySQL Truncate-Load:
`TRUNCATE` commits on its own, so a run that fails after the clear leaves the table empty. `EFCore.BulkExtensions` and `Pomelo.EntityFrameworkCore.MySql`
have left the build, and `Moberg.Beacon.Core` no longer brings the SQL Server EF Core provider with it.

### Under the hood

- Beacon's admin standing comes from the stored user's live roles, not from the session's role claim (see the upgrade
  list). Demoting someone takes effect on their next request.
- `/beacon/mcp` accepts MCP credentials only: an API key or a mapped bearer token.
- Every SQL gate request now carries a row-level security context. This is groundwork: 5.0 filters no rows, and the
  lock `Beacon:RowSecurity:Enabled` stays off (a host that sets it on does not start).

## New packages

| Package | What it is |
|---|---|
| `Moberg.Beacon.Gateway` | The MCP gateway for your own application |
| `Moberg.Beacon.Testing` | Test helpers for a gateway host's MCP tools |
| `Moberg.Beacon.Doctor` | The `beacon-doctor` .NET tool |
| `Moberg.Beacon.AI.Bedrock` | The AWS Bedrock LLM provider, previously inside `Moberg.Beacon.AI` |
| `Moberg.Beacon.AI.Embeddings.Onnx` | Local ONNX embeddings for semantic retrieval, previously inside `Moberg.Beacon.AI` |

## Upgrade from 4.x

Upgrade every `Moberg.Beacon.*` package to `5.0.0` together, then go through this list. Most hosts need only the first
two items.

- [ ] **Apply the new migration.** `AddRowSecurityModel` adds five tables in the `beacon` schema and a column on
      `data_sources`, on PostgreSQL and on SQL Server. A host that calls
      `Beacon.Core.ServiceConfiguration.UseBeacon(app.Services, createSchema: true)` applies it at startup. A host
      that migrates in a separate step can call `BeaconPostgreSqlMigrator.MigrateAsync(...)` or
      `BeaconSqlServerMigrator.MigrateAsync(...)` from it. → [Metadata database](/integrate/database/)
- [ ] **Bedrock users: add the package.** Reference `Moberg.Beacon.AI.Bedrock` and call `services.AddBeaconBedrock()`
      (before or after `AddBeaconAI`). Without them, Bedrock is not available and AI calls fail with
      "LLM provider Bedrock is not installed". → [AI providers](/integrate/ai/)
- [ ] **Semantic retrieval: add the embeddings package.** Reference `Moberg.Beacon.AI.Embeddings.Onnx` and call
      `services.AddBeaconOnnxEmbeddings()` (before or after `AddBeaconAI`). `AddBeaconEmbeddings()` is obsolete and no
      longer loads the model. Without the package, retrieval falls back to keywords; with
      `Beacon:Embeddings:Enabled` on, the host logs one warning the first time retrieval asks for embeddings. → [AI providers](/integrate/ai/)
- [ ] **Migration targets: register the connector.** A data-migration run writes through the destination's connector,
      so a PostgreSQL, SQL Server or MySQL target needs that connector package and its `Add<Engine>Connector()` call.
      A run into an engine without one fails before Beacon decrypts the target's credentials. If you run MySQL
      Truncate-Load jobs, keep a way to reload the table: a failed run leaves it empty.
      → [Data migration](/features/data-migration/)
- [ ] **Central package management: raise your pins.** If restore fails with `NU1109` ("Detected package downgrade"),
      raise each pinned package to the version the message names (EF Core and `Microsoft.Extensions.*` patches,
      `ClosedXML`). → [Packages](/integrate/packages/)
- [ ] **No browser sessions on `/beacon/mcp`.** A signed-in browser session, Beacon's or yours, now gets `403` there.
      MCP clients use an API key or a mapped Entra token. The MCP playground is not affected: it calls `/beacon/api`.
      → [Connect AI clients](/mcp/connect/)
- [ ] **Hosts that own sign-in: grant Admin in Beacon.** While Beacon manages users, Admin comes from the Beacon user's
      own roles. An identity-provider role named `Admin` (an Entra app role, for example) no longer makes someone
      Beacon's Admin: grant the Admin role to their Beacon user. Functional permissions mapped with
      `Beacon:Authorization:IdpRoles` are unchanged. Hosts without Beacon user management keep the claim.
      → [User management](/security/user-management/)
- [ ] **Hosts that use Core without the API or MCP packages:** the request principal must be registered. Call
      `AddBeaconApiServices`, `AddBeaconCookieAuthentication` or `AddBeaconMcp`, or register your own with
      `services.UseRequestPrincipal<T>()`. `IHttpContextAccessor` alone no longer identifies the caller.
      → [Host wiring](/integrate/host-setup/)
- [ ] **SQL Server provider no longer transitive.** `Moberg.Beacon.Core` no longer references
      `Microsoft.EntityFrameworkCore.SqlServer` or `EFCore.BulkExtensions`. A host on SQL Server already references
      `Moberg.Beacon.Core.SqlServer`. Add your own reference only if your own code used those packages through Beacon.
      The same goes for `AWSSDK.BedrockRuntime` and the ONNX packages, which `Moberg.Beacon.AI` no longer brings.
- [ ] **Code that calls Beacon's internals:**
  - `SqlGateRequest` takes a `RowSecurity` argument, which you get from `IRowSecurityResolver`.
  - The `LlmProviderFactory(accessor, logger)` constructor is obsolete. Resolve the provider registrations from DI.
  - `Constants.Migration.MaxFailedRowsBeforeStop` is gone.
  - `IMigrationBulkContextProvider`, `MigrationBulkContextFactory` and `DynamicDbContext` are removed with
    `EFCore.BulkExtensions`, and `SqlServerDataTransferManager` and `ObjectDataReader<T>` with the old SQL Server
    bulk path. Migration writes use the connectors' `IMigrationBulkWriter`.
  - `BedrockProvider` moved to the `Beacon.AI.Bedrock` assembly and `IHostEndpointDispatchMiddleware` to `Beacon.MCP`.
    Both keep their namespaces: recompile.
  - `SqlClientTransportInspector` has an abstract `Read(string)` method, so a class of your own that derives from it
    must implement it.
  - `DatabaseAuthorizationProvider`'s constructor takes `IBeaconRequestPrincipal`, and its `(IUserManagementService)`
    overload is gone.
  - `AuthenticationPathPrefixes.Matches(PathString)` is gone: use `BeaconRequestPaths.Matches`.

## Behaviour changes worth knowing

| Area | In 5.0 |
|---|---|
| MySQL migration runs | All-or-nothing on InnoDB. A run no longer ends as a partial success. A Truncate-Load that fails after the clear leaves the table empty. Upsert matches on any unique key and no longer needs the `CREATE TEMPORARY TABLES` privilege. |
| AI provider | Choosing a provider that needs an API key requires typing a key. Saving or testing a provider that is not installed is refused while AI is on. |
| Admin standing | A user who loses the Admin role loses Admin routes on their next request, not at the next session revalidation. |
| PostgreSQL and SQL Server migration runs | All-or-nothing: the writes and the key lookup share the run's transaction, with no row-by-row fallback. An Upsert into a table without a primary key fails. An unqualified SQL Server table means `dbo`. |
| SQL Server migration Insert | Keeps source identity values and NULLs (writing identity values needs `ALTER` on the table) and checks CHECK and foreign-key constraints: a violating row fails the run. |
| XLSX attachments | Dates keep a date format per cell, `DateOnly` and `DateTimeOffset` are written as dates, and a report with no rows is an empty workbook instead of an error. |

## After 5.0.0

These changes are on `main` and ship in the next release after 5.0.0.

### OpenTelemetry: the MCP SDK's spans need `AddBeaconMcpSdkTracing()`

`AddBeaconInstrumentation()` on the tracer provider no longer subscribes to the MCP SDK's own `tools/call` spans
(source `Experimental.ModelContextProtocol`); it adds only Beacon's `"Beacon"` source. A host that upgrades loses those
spans until it also calls `AddBeaconMcpSdkTracing()` on the same builder, which adds the source and clears the status
descriptions the SDK writes (they can carry an error result's content). Do not add `Experimental.ModelContextProtocol`
yourself: that bypasses the scrubber. The meter extension is unchanged.

### OpenAI and Azure OpenAI over plain HTTP

OpenAI and Azure OpenAI now go over plain HTTP, as Claude already did, so `Moberg.Beacon.AI` no longer brings the
`OpenAI`, `Azure.AI.OpenAI` or `Azure.Core` packages. Requests keep the SDKs' wire format and retry policy (up to three
retries on 408, 429 and 5xx, honouring `Retry-After` up to 60 seconds). Redirects are not followed, so an API key never
travels to a redirect target. Failures name the HTTP status and the provider's error code, never the response body, and
the request queue does not resend a call that failed with a status, since the provider already retried it.

This also fixes Azure OpenAI, which failed on every call in 4.x and 5.0.0 with a `MissingMethodException`.

When you upgrade:

- [ ] **Packages no longer transitive.** If your own code used `OpenAI`, `Azure.AI.OpenAI` or `Azure.Core` through
      Beacon, reference them yourself.
- [ ] **Code that builds providers itself:** `OpenAiProvider` and `AzureOpenAiProvider` keep their constructors but
      are obsolete. Providers are built through the `ILlmProviderRegistration`s that `AddBeaconAI()` installs, and a
      host's own registration for a built-in provider now wins whatever the call order.

### Parameter placeholders have a shape

A step parameter's placeholder must be `{identifier}`: letters, digits and underscore, starting with a letter or
underscore (so `{1}` is refused, although the editor's auto-detect accepts digits). An empty placeholder is refused, it
must be distinct within the step, and a multi-step save now also requires every placeholder to occur in its step's SQL.
Beacon checks it when a query is created or edited, when an AI actor proposes a change and when a query is newly exposed
as an MCP tool. Stored queries keep running as they are, and restoring an old version keeps its placeholders as stored,
also on an exposed tool. An already-exposed tool keeps running and can be edited or disabled; only newly exposing it
needs the shape. The next edit of a stored query asks for a valid placeholder.

When you upgrade:

- [ ] **Hosts or scripts that create queries through the API:** send `{name}` placeholders. A bare word, a quoted or
      spaced placeholder is refused with the parameter's name.

### Stronger password hashes, checked user names

Internal users' passwords are hashed at 600,000 PBKDF2 iterations, and the count is stored in the hash. Existing
hashes keep working and are upgraded at each user's next successful password sign-in
([Password hashes](/security/user-management/#password-hashes)). Creating a user, and first-run setup, now trim the user
name and e-mail address and refuse a user name outside 3 to 100 characters or with control characters, an e-mail address
that is not one plain address, and (setup) a password confirmation that differs. Editing a user keeps a value sent back
exactly as stored, and trims and checks only the fields that change.

When you upgrade:

- [ ] **Rollback:** an earlier version cannot read an upgraded hash. After a rollback, reset the passwords of internal
      users who signed in on this version.
- [ ] **Scripts that create users through the API:** send a user name of at least 3 characters and a plain e-mail
      address (or none).

### Security headers and an origin check on Beacon's routes

Beacon's responses now carry `X-Content-Type-Options`, `X-Frame-Options: DENY`, `Referrer-Policy: strict-origin` and a
`Permissions-Policy`, and responses under `/beacon` a Content-Security-Policy that allows scripts, styles and workers from
Beacon's own origin only and no framing. A new origin check looks at state-changing, realtime-hub and anonymous Beacon
requests and, in this release, only logs the ones from a foreign origin. `UseBeaconAuthentication()` adds both; your own
routes are untouched. See [Security headers and the origin check](/integrate/host-setup/#security-headers-and-the-origin-check).

When you upgrade:

- [ ] **Hosts that frame Beacon or load it into another page's content:** `frame-ancestors 'none'` and `X-Frame-Options:
      DENY` now refuse it. Send your own policy on those responses, or set `Beacon:Security:Csp` to `ReportOnly`.
- [ ] **Behind a proxy:** set `Beacon:PublicBaseUrl` (or `Beacon:Security:AllowedOrigins`), watch the log for the origin
      check's warnings, then set `Beacon:Security:OriginGuard` to `Enforce`. A later release is planned to make `Enforce` the default.
- [ ] **Optional:** call `app.UseBeaconSecurityHeaders()` before `UseStaticFiles()` so the UI's files carry the headers too.

### Retention by default

A new data retention job can keep run history and logs bounded (see [Data retention](/getting-started/configuration/#data-retention-beaconretention)):
with `Beacon:Retention:Days` set it deletes rows of subscription runs, notifications, anomaly baselines and events, AI
actor runs and plans, migration runs, MCP eval runs and the execution log older than the window (90 days recommended; the MCP audit's own window, 365 days
recommended). `Beacon:Retention:ContentDays` (30 recommended for regulated deployments) clears the SQL text, result
snapshots and model output of older rows, and `Beacon:Retention:Locked` refuses any window that keeps data forever.
Every window defaults to keep forever. The content lock
(`RetainQueryContent` off globally, `Beacon:Mcp:ForceNoContentRetention`) now also covers those stores outside MCP.

When you upgrade:

- [ ] **Nothing is deleted on upgrade.** Retention is off until you set a window; while none is set the host logs one
      Information at startup (`RetentionUnconfigured`). Set the recommended windows to start purging.
- [ ] **Schedule the job.** Hosts with their own scheduler call `IDataRetentionService.RunAsync` daily; the sample host
      runs it as the Warp job `data-retention`.
- [ ] **Content lock wider.** With `RetainQueryContent` off globally or `ForceNoContentRetention` on, subscription
      result snapshots, the SQL text of runs and of the execution log, AI actor output and migration statements are no
      longer stored, and result snapshots stored before are cleared by the retention job.

### Every declared foreign key becomes a relationship

A column that takes part in more than one foreign key (for example `tenant_id`, referencing `tenants` on its own and
`x` together with `x_id`) now yields a relationship for each of them, so the composite key keeps both of its column
pairs. Before, Beacon kept one foreign key per column, and which one depended on the order the catalog returned. This
applies to SQL Server, Azure Synapse, PostgreSQL and MySQL sources. The column's own foreign-key fields keep naming one
target: the foreign key whose constraint name sorts first.

When you upgrade:

- [ ] **Data sources with overlapping foreign keys:** more foreign-key relationships appear after the next metadata
      refresh. Nothing changes until a source is refreshed, and no relationship is removed.

### Behaviour changes in the security hardening

Each protection now has its own page with every setting and worked examples. Start with the [hardening guide](/security/hardening-guide/) or look a key up in the [security settings reference](/security/settings-reference/).

| Area | Now |
|---|---|
| Outbound addresses | The REST API and Databricks connectors and the LLM clients resolve the host when they connect and never connect to a link-local or cloud metadata address. The two connectors also refuse loopback unless `Beacon:DataSources:Outbound:AllowLoopback` is `true`, and private networks while `Beacon:DataSources:Outbound:AllowPrivateNetworks` is `false` ([HTTP data-source addresses](/getting-started/configuration/#http-data-source-addresses)). An Azure OpenAI endpoint must be `https`, except on a loopback host or with `Beacon:LLM:AllowInsecureEndpoint` ([AI / LLM](/getting-started/configuration/#ai--llm)). |
| Connection options | A new connection that names a client certificate or key file on the Beacon host is refused unless `Beacon:DataSources:AllowHostCredentials` is `true`; stored ones keep working with a Warning. A CA file is still accepted. |
| Warehouse functions | Functions that reach models, storage or secrets (BigQuery `ML.`/`AI.`, Databricks AI and secret functions, Snowflake Cortex, PostgreSQL HTTP, S3 and cloud-model extensions, MySQL Lambda and HeatWave ML, SQL Server AI and REST calls) are refused, with read-only enforcement on or off ([the full list](/security/authorization/)). |
| Previews | A query or step preview run by someone who may not write in the query's project (a Viewer, for example) is PII-masked, as a subscription delivers it, and says so. |
| Error responses | Under `/beacon/api`, only Beacon's own `InvalidOperationException` answers 400 with its message. One thrown by a library, or by your own code on a Beacon route, answers 500 `Internal server error` ([Error responses](/integrate/host-setup/#error-responses)). |
| Failure logs | Failures are logged by exception type, error code and stack frames, never by message: the message can carry SQL, values or connection details. |
| Sign out everywhere | Also refuses the user's bearer tokens issued before it, on the REST API and `/beacon/mcp` ([Sign-in sessions](/security/user-management/#sign-in-sessions)). API keys are not affected. |
| Password change | The new password must differ from the current one. |
| MCP tool results | Every successful tool result ends with a text block saying its content is data, not instructions. `Beacon:Mcp:DataNotice: false` turns it off ([Connection details](/mcp/server/#connection-details)). |
| MCP server card | `/.well-known/mcp/server-card.json` shows the major version only; the exact version reaches authenticated clients at `initialize`. |
| Regulated profile | `Beacon:Profile: Regulated` requires more settings, among them a data-source host list, the approval workflow (not in the MCP gateway) and the browser protections, judged also when set in code ([Regulated profile](/getting-started/configuration/#regulated-profile-beaconprofile)). Without the profile, startup warns only on the settings it always judged and notes the others once (event 9133). |

When you upgrade:

- [ ] **Apply the `AddUserTokensValidAfter` migration before starting** the new version: it adds the column that sign
      out everywhere writes and every bearer token is checked against.
- [ ] **HTTP data sources on the Beacon host** (`localhost`, a sidecar or a tunnel): set
      `Beacon:DataSources:Outbound:AllowLoopback` to `true`.
- [ ] **Client certificate or key files in connection strings:** set `Beacon:DataSources:AllowHostCredentials` to
      `true` for those sources.
- [ ] **Regulated deployments:** run once without the profile, read the 9130 and 9133 report and set each key it names.

### Single sign-on has its own scheme and paths

Beacon's single sign-on no longer takes the framework's OpenID Connect defaults, so your application can run its own
sign-in on them beside Beacon ([Beside your own OpenID Connect sign-in](/integrate/authentication/#beside-your-own-openid-connect-sign-in)).
A host that moved its own sign-in off the defaults to make room for Beacon can move it back. The scheme is now
`Beacon.Oidc` (`BeaconAuthenticationDefaults.OidcScheme`), not `OpenIdConnect`, and its paths are under `/beacon`:

| Path | Before | Now |
|---|---|---|
| Sign-in callback (`CallbackPath`) | `/signin-oidc` | `/beacon/signin-oidc` |
| Signed-out callback (fixed) | `/signout-callback-oidc` | `/beacon/signout-callback-oidc` |
| Front-channel sign-out (`FrontChannelLogoutPath`, new) | `/signout-oidc` | `/beacon/signout-oidc` |

Startup now fails when another OpenID Connect scheme answers one of these paths, and when `CallbackPath` or
`FrontChannelLogoutPath` is not a path or is under `/beacon/api` or `/beacon/mcp`.

When you upgrade:

- [ ] **`CallbackPath` never set:** add `<origin>/beacon/signin-oidc` as a redirect URI of the app registration before
      you upgrade (Entra accepts several), or keep the old path by setting `Beacon:Authentication:Oidc:CallbackPath`
      to `/signin-oidc`. Without either, single sign-on fails with `AADSTS50011`; password and break-glass sign-in are
      unaffected.
- [ ] **Front-channel sign-out on:** register `<origin>/beacon/signout-oidc` as the front-channel logout URL, or set
      `FrontChannelLogoutPath` to `/signout-oidc`. At the new path the session is readable, so a request whose `sid`
      or `iss` does not match the session no longer ends it.
- [ ] **Code that names Beacon's scheme:** anything that configured, challenged or authenticated `OpenIdConnect` to
      reach Beacon's sign-in (`Configure<OpenIdConnectOptions>("OpenIdConnect", …)`, `AuthenticationSchemes`) names
      `BeaconAuthenticationDefaults.OidcScheme` instead.
- [ ] A sign-in started before the upgrade and finished after it fails once; the user signs in again.

### Websites as a knowledge source

A project can import the public pages of one website, from its sitemap or from a start address, next to Confluence pages.
Beacon follows the site's `robots.txt`, signs in nowhere and runs no JavaScript. Off by default, with a lock of its own
(`Beacon:KnowledgeSources:Website:Enabled`) and the host list knowledge sources share. See
[Website knowledge sources](/mcp/website/). The migration `AddWebsiteKnowledgeSources` adds one nullable column, in both
providers.

### Writes to imported documents no longer read their whole source

A pushed document, an upload, a question-and-answer pair or a delete now reads only the documents it names and lets the
database count what the source holds, so archived documents no longer slow later writes. The migration
`AddDocumentCanonicalPath` adds one nullable column and two indexes to the imported documents, in both providers, and fills
the column for paths of plain ASCII characters. Rows with other characters in their path are filled by the next writes to their source, at
most 500 per write; nothing to do for you.

### Written documents are embedded in the background

A write of imported documents can now answer once the documents are stored: a background job, one per project at a time,
embeds them, so loading many documents no longer runs one embedding pass after another. Until then a document is found by
keyword. The list of imported documents says which are pending (`indexing`), and the project's **Documentation** tab marks
them. The migration `AddDocumentIndexingQueue` adds one nullable column to the projects, in both providers.

- [ ] **Your own `IBeaconScheduler`:** nothing to change; writes embed in their request, as before. To move it to a job,
      return `true` from `IndexesDocumentsInBackground` and implement `EnqueueDocumentIndexing`.
      → [Background jobs](/integrate/background-jobs/#the-contract)
- [ ] **Clients of the push and question-and-answer routes:** the answer has a new field, `indexingPending`. On a host with
      the job, `reindexFailed` is `false` for a document whose embedding the job has not done yet.
- [ ] **Code that calls `IImportedDocumentWriter`:** `ImportedDocumentWriteResult.IndexingPending` is new.

### Name your own sign-in scheme

`options.Authentication.HostSchemes` names the authentication schemes of your application whose signed-in user Beacon
accepts on its own routes and on the realtime hub. Until now Beacon looked for a scheme named `Cookies` only. Empty by
default, and nothing changes until you set it. → [Name your sign-in scheme](/integrate/authentication/#name-your-sign-in-scheme)

- [ ] **You named your cookie scheme `Cookies` for Beacon, or turned realtime off:** you can give the scheme its own name
      and list it in `HostSchemes`.

### Sign out when your app owns sign-in

`ExternalLoginOptions.LogoutUrl` names your app's sign-out page: the UI then shows **Sign out** and opens it. Unset by
default, and then no **Sign out** is shown, as before. **Sign out everywhere** is no longer offered to someone signed in
with your app's session, for themselves or for other users: it never ended such a session.
→ [Ending your app's session](/integrate/authentication/#ending-your-apps-session)

### Beacon's requests run on Warp's mediator, not MediatR

Beacon's packages no longer reference MediatR. Their in-memory requests run on the mediator of
[Moberg Warp](https://moberghr.github.io/warp/), the small package `Moberg.Warp.Mediator`: no database and no job runner.
The REST API, the MCP tools and the database do not change. If your host sends none of Beacon's requests itself and uses
neither MediatR nor Warp, there is nothing to do.

- [ ] **Code that sends Beacon's requests through `IMediator`:** replace `using MediatR;` with `using Warp.Core.Handlers;`.
      `Send(request, cancellationToken)` stays; `Send(object)` does not exist. A request without a result is now
      `IRequest<Unit>`, with `Unit` from `Warp.Core.Handlers`.
- [ ] **A host that uses MediatR for its own code:** add the `MediatR` package reference to your project; Beacon no longer
      brings it. The two run side by side, but `IMediator` names a type in each, so a file that needs both spells one out.
- [ ] **MediatR behaviours that also ran around Beacon's requests** (logging, metrics): write them as Warp's
      `IPipelineBehavior<TRequest, TResponse>`, whose method is `HandleAsync` and whose `next` takes the request and the token.
- [ ] **A host on Warp:** move every `Moberg.Warp.*` package to 11.0 or later first, and apply Warp's schema migrations
      ([Warp's release notes](https://moberghr.github.io/warp/docs/releases)). Earlier versions declare the mediator's types
      themselves, so the same names would exist twice.
- [ ] **Your own `SystemWorkBehavior`, and any other Warp behaviour meant for jobs:** constrain it,
      `where TRequest : IJob, IRequest<TResponse>`. Warp runs one pipeline for jobs and requests, so an unconstrained one now
      runs around Beacon's requests too, and one your code sends with no signed-in caller would count as system work, with
      access to every project. → [Background jobs](/integrate/background-jobs/#reference-implementation-moberg-warp)
- [ ] **Your own Warp requests and jobs** now also pass Beacon's project authorization check. It acts on a request that
      implements `IProjectAuthorizedRequest`, and on a caller who may be served imported documents only, who is refused.
- [ ] **`ScopePerSend` in Warp's mediator options:** turn it off in the process that serves Beacon. The start fails while it
      is on, because Beacon's handlers belong to the request's scope.
- [ ] **Tests that start several hosts in one process**, one with `AddBeaconAI` and one without: the mediator registers the
      handlers of every assembly whose code has run, so `ValidateOnBuild` (on by default in Development) can fail in the
      host without AI. Turn it off there, or run the two in separate processes.

### Document retrieval states an audience

Imported documents now have an audience: `Project` (the default), `SignedIn` or `Public`. A knowledge source has one for
all its documents, a host document has its own. Everything stored keeps `Project`, and Beacon's own tools and API serve
what they served before. A DataSourceAdmin who is a project admin changes a source's on the project's **Knowledge** tab
([Audience](/mcp/confluence/#audience)); a host sets `ExposeDocs(o => o.Audience = …)`
([Audience](/mcp/host-docs/#audience)). The migration `AddDocumentAudience` adds
three columns, in both providers, and rewrites no row.

A credential can be limited to an audience: an [API key](/security/api-keys/#keys-that-are-served-documents-only) when it
is issued, and [Entra callers](/mcp/entra-callers/#callers-that-are-served-documents-only) in configuration. One narrower
than `Project` is served imported documents and nothing else, on MCP and REST. `search`, `get_documentation` and
`get_context` also take an `audience` argument, to ask for less than the credential allows; asking for more is refused.

When you upgrade:

- [ ] **Code that calls or implements Beacon's retrieval:** these members take a `DocumentAudienceScope`
      (`Beacon.Core.HostDocs`), which is part of the search itself. Pass `DocumentAudienceScope.Project` to keep today's
      results.
  - `IKnowledgeGraphService.SearchProjectAsync(query, projectId, audience, maxResults, ct)`
  - `IKnowledgeGraphService.GetRelevantDocChunksAsync(projectId, question, audience, topK, ct)`
  - `ImportedDocumentServing.WhereServed(audience)`, for documents and for chunks
  - `ImportedDocumentQueries.ListForProject`, `ById` and `ByPathOrTitle`, as the last argument
- [ ] **Code that calls or implements `IApiKeyService`:** `GenerateApiKeyAsync` has a new parameter,
      `maxDocumentAudience`, before the cancellation token. Name the token (`ct:`) or pass
      `DocumentAudience.Project` before it.
- [ ] **Code that mints Beacon's scoped principals itself** (`auth_method` `api_key` or `mcp_caller`): add the claim
      `max_document_audience` with the value `Project`. A scoped caller without it is served public documents only.
- [ ] **A custom `IMcpCallerMapper`:** nothing to change; `McpCaller.MaxDocumentAudience` is `Project` unless you set it.
      If you set it, implement `GetMaxDocumentAudienceAsync` as well, which limits the same caller on `/beacon/api`.
      → [Limiting the audience in your own mapper](/mcp/entra-callers/#limiting-the-audience-in-your-own-mapper)
- [ ] **A custom `IImportedDocumentWriter`:** store `ImportedDocumentInput.HostAudience` on
      `ProjectImportedDocument.HostAudience`, also for a document whose content did not change. A writer that does not
      leaves a document's audience as it was.

### Imported documents are shown by a name that is unique in the project

Two sources of one project can hold the same path, and `get_documentation` used to return the oldest of them. The MCP
tools now show an imported document by its [name](/mcp/host-docs/#document-names), the source key, `#` and the path
(`push:13#readme.md`), and `get_documentation` reads a document by it.

- [ ] **MCP clients and prompts that parse tool output:** `search`, `get_context` (also `format: "agents_md"`) and the
      listing of `get_documentation` show `docs:dir:docs#readme.md` where they showed `readme.md`. Pass the shown text as
      `document`, unchanged. The answer's `Imported document` line still shows the path and the source key apart.
- [ ] **Stored paths and titles** (an `AGENTS.md` generated before, a saved prompt) keep working while one document
      matches. A path several sources use is now an error that lists the names, as a shared title already was; its text
      changed to `Several imported documents match …`.
- [ ] **Your own rendering of `IKnowledgeGraphService.SearchProjectAsync`:** `ImportedDocumentSearchResult` has a new
      `SourceKey`.

### In-process document imports are audited and keep to their own keys

A write through `IImportedDocumentWriter` that changes something now records one `knowledge_sources.documents_imported`
event, ids and counts only, in the same transaction. That covers your own code, the `ExposeDocs` sync, and the Confluence
and website syncs, next to their `source_synced` event. Source keys that start with `docs:dir:` or `docs:res:` belong to
`ExposeDocs`. → [Importing documents](/integrate/host-services/#importing-documents)

- [ ] **Code that writes under a key starting with `docs:dir:` or `docs:res:`:** the write now throws `ArgumentException`.
      Use a key of your own. In a project with an `ExposeDocs` registration the next start archives the documents under the
      old key; in another project they stay and are served until you register one there and start once.
- [ ] **Code that writes into a project `ExposeDocs` uses:** the sync no longer archives documents under your own keys at
      startup. If you relied on that to clean up, archive them yourself with an empty `CompleteSet`.
- [ ] **A singleton that injects `IImportedDocumentWriter`:** resolve it from a scope instead. The writer now uses a scoped
      service, and the container refuses it in a singleton where scopes are validated (in Development by default).
- [ ] **A job that writes documents:** call `IRunAsScope.RunAs` or `ISystemWorkScope.MarkAsSystemWork` before the write, so
      the event names who acted. `RunAs` after the write in the same scope throws.

### The saved-query executor is internal

**This is a breaking change for a host that used `ISavedQueryToolExecutor`.** The interface was public only because
Beacon's packages share it. It trusts its caller to pass an approved definition and writes no MCP audit row, so host code
could run a saved query without either. Saved query tools and embedding work as before.

- [ ] **Code that injects, calls or replaces `ISavedQueryToolExecutor`:** it no longer compiles. Run saved queries as
      [saved query tools](/mcp/saved-query-tools/) over MCP, or through [embedding](/integrate/embedding/).

### Migration adds the system roles

`UseBeacon` and the standalone migrators now add the system roles that are missing (Admin, Editor, Viewer and the
functional roles) right after the migrations, so they exist before the first request on every host.
→ [System roles](/integrate/database/#system-roles)

- [ ] **Code that calls `IRoleService.SeedSystemRolesAsync()` before it creates users:** no longer needed on a host that
      migrates this way. It keeps working. A schema applied from a SQL script or with `dotnet ef` still needs it.
- [ ] **A standalone migrator on a host that renames functional roles** (`Beacon:Authorization:Roles`): pass
      `BeaconPostgreSqlMigrator.MigrateAsync` or `BeaconSqlServerMigrator.MigrateAsync` your `RoleMappingOptions`. Without
      it they also add the default names, as roles that grant nothing.
- [ ] **An invalid `Beacon:Authorization` mapping:** `UseBeacon` now throws before it touches the database. Before, it
      migrated and the host failed at startup.

### A registration for processes that only run jobs

`AddBeaconWorker` registers a process that runs Beacon's jobs and serves none of its routes. It needs neither
`Moberg.Beacon.Api` nor an `IBeaconScheduler`, and it does not start with an encryption key that reads none of the stored
values. → [Worker process](/integrate/worker/)

- [ ] **A worker you registered with `AddBeacon` or `AddBeaconServices`:** it keeps working. To switch, change the call and
      remove your own `IBeaconUserContext` and the scheduler that does nothing. User management must be on, as in the web
      host.

### A host that owns sign-in can keep Beacon's users in step

Register an `IBeaconHostUserResolver` with `AddHostUserResolver<T>()` and your application decides who may use Beacon
and with which roles, for the sessions it signs in: Beacon creates and updates the user, and disables one your resolver
refuses. It replaces calls to `GetOrCreateExternalUserAsync` and the obsolete `AssignRoleAsync` / `RemoveRoleAsync`
from host code. Nothing changes without a resolver.

- **Apply the new migration.** `AddUserHostDisabledTime` adds one nullable column to `users`, on PostgreSQL and on SQL
  Server.
- **Users you created earlier are taken over**, unless you stored them with an identity provider that is an `http(s)` address
  or starts with `entra:`. Those are refused.
- **Roles you gave earlier stay.** The resolver takes away only roles it gave itself; remove others on the Users page.

→ [Keep users in step from host code](/security/user-management/#keep-users-in-step-from-host-code)

### The execution log purge logs event 9117

The execution log's retention purge (`ExecutionLogPurged`, category `Beacon.Audit`, Information) now logs event id 9117.
It used 9111, the id of `McpAuditVerificationFailed` (Error), so the two could not be told apart by number. 9111 now
means failed MCP audit verification only.
→ [Shipping to a SIEM](/security/audit-trail/#shipping-to-a-siem)

- [ ] **Log filters, alerts or dashboards that read the execution log purge by event id:** change 9111 to 9117. Alerts on
      failed MCP audit verification keep 9111.

### SQL Server driver 8

Beacon's SQL Server and Azure Synapse connectors (`Moberg.Beacon.Connector.SqlServer`,
`Moberg.Beacon.Connector.AzureSynapse`) now use `Microsoft.Data.SqlClient` 8.0.0 on .NET 10 and .NET 11. In a host that
has either, Beacon's own SQL Server store (`Moberg.Beacon.Core.SqlServer`) runs on that driver too; without them, the
store keeps the driver EF Core brings. What the driver changes:

- **`MultiSubnetFailover` is on for TCP** when the connection string does not set it. The driver tries every address the
  server name resolves to at once and keeps the first that answers. On Windows, a remote server without a protocol prefix
  is no longer retried over Named Pipes. It stays off with a failover partner, Named Pipes, Shared Memory and LocalDB.
- **Waiting for a pooled connection counts against `Connect Timeout`** on every open (`Connect Timeout=0` still waits
  without limit), so under pool contention an open can time out sooner.
- **SQL Server `float16` vector columns are read as native vectors**, not JSON text. `Vector Type Support=v1` in the
  connection string keeps text.
- **`Type System Version=SQL Server 2005` is removed.** A connection that sets it fails to open.

Data sources under connection approval keep their approval. The approval still compares `MultiSubnetFailover` with the
driver's earlier default (off), so a connection approved before the upgrade still matches. The same rule means that
adding `MultiSubnetFailover=False` to a connection string that did not name it needs no new approval.

When you upgrade:

- [ ] **Keep the earlier behaviour where you need it:** set `MultiSubnetFailover=False` in that connection string, which
      also keeps the Named Pipes fallback. For the whole process, set the driver's switches before anything uses
      SqlClient. Beacon sets neither, because they apply to every SqlClient connection in the process, yours included:

  ```csharp
  AppContext.SetSwitch("Switch.Microsoft.Data.SqlClient.EnableMultiSubnetFailoverByDefault", false);
  AppContext.SetSwitch("Switch.Microsoft.Data.SqlClient.UseOverallConnectTimeoutForPoolWait", false);
  ```

- [ ] **Your own SqlClient reference:** next to one of these connectors, a direct reference to `Microsoft.Data.SqlClient`
      7.x fails restore with `NU1605`. Raise it to 8.0.0, and `Microsoft.Data.SqlClient.Extensions.Azure` with it
      (mismatched versions warn `SQLCLIENT001`). With the Azure extension, a direct `Azure.Identity` reference needs
      1.21.0 or later.

### .NET 11 packages in .NET 10 builds

The MCP SDK (2.5) and OpenTelemetry (1.22) now depend on the .NET 11 releases of the `Microsoft.Extensions.*`
abstractions and `System.Diagnostics.DiagnosticSource`, also on .NET 10. A .NET 10 host therefore gets those packages
in place of the framework's 10.0 copies. EF Core, ASP.NET Core and Npgsql stay on 10.0 there.

- [ ] **A direct reference to one of those packages at 10.x** fails restore with `NU1605`: raise it to the version
      restore names, or remove it.

### API result paths read `^` and `$` literally

The JSONPath of an API data source's result mapping (`ArrayPath` and the column paths) now reads `^` and `$` inside
`match()` and `search()` as literal characters, as the regular-expression format JSONPath uses (RFC 9485) requires. A
filter that used them as anchors now matches differently without an error: it returns fewer rows, or a negated filter
returns rows it used to leave out.

- [ ] **API data sources with `^` or `$` in a `match()` or `search()` filter:** `match()` already matches the whole
      value, so drop the anchors there. Write `search(@.name, '^abc')` as `match(@.name, 'abc.*')`.

## Release notes

The full list of changes is on the [5.0.0.0 release](https://github.com/moberghr/beacon/releases/tag/5.0.0.0).
