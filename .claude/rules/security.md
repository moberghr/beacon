# Security & Compliance

> §1.x — Auth, secrets, audit, PII. Always loaded: the short core of every rule, which holds everywhere in the repo.
> The detail is in the `security-*.md` files next to this one. Claude Code loads each when you open a file it covers.
> Before you plan or review a change in one of these areas, read its file first (table at the end). A rule number cited in code leads to its file the same way.

## Secrets

- §1.1 **Connection-string encryption is mandatory.** All data-source connection strings are encrypted at rest using `Beacon:EncryptionKey` (required config). NEVER store plaintext connection strings in the database, in entities, in tests, or in fixture files.
  - Never weaken the startup key check, encrypt with a previous key, or log a key.
  - Never disable certificate validation in code or docs. A new connection path goes through `IDataSourceConnectionResolver` or `IDataSourceTransportPolicy`.
- §1.2 **No secrets in source.** NEVER hardcode connection strings, API keys, encryption keys, OIDC client secrets, or LLM provider keys in `.cs`, `.tsx`, `.json`, or test files. All sensitive values come from user secrets, environment variables or the host's secret store, or the encrypted store. `appsettings.json` is tracked in git: a real value never goes into it.

## API keys

- §1.3 **API keys are SHA256-hashed before storage.** The raw key is shown to the user exactly once at creation and never persisted in plaintext. Never log or echo the raw key.
- §1.4 **Scoped keys only.** API keys carry scopes (`Read`, `Execute`, `Admin`) and optional project restrictions — enforce both on every request, not just the scope. A key also carries `MaxDocumentAudience`, the highest document audience it may be served, set at creation (`CreateApiKeyCommand`), never changed and part of the `ApiKeyCreated` event; anything narrower than `Project` limits the key to imported documents (§1.18).

## Project access and data

- §1.13 **Project access has one decider: `IProjectAccessEvaluator`.** Never re-derive it in a handler from `allowed_projects`, roles or membership rows.
  - Every mediator request is exactly one of `IProjectAuthorizedRequest`, `IProjectFilteredRequest` or `[ProjectScopeExempt("reason")]`. Refuse with `BeaconForbiddenException` (403) or `BeaconNotFoundException` (404), never `UnauthorizedAccessException`.
  - Off-request code marks its scope through `ISystemWorkScope` or runs as its owner through `IRunAsScope`; an unmarked scope gets nothing.
- §1.12 **Grounding retrieval is project-scoped, and scoping is authorization.** Glossary terms, golden exemplars, learned patterns, and replay eval cases are filtered by the caller's authorized `projectId` — NOT by data source. A data source shared across projects must never leak one project's questions, SQL, or definitions into another's prompt.
- §1.14 **Data migration is the only write path, and it is segregated.** Off by default; Beacon never reads a write target.
- §1.16 **Retention and the content lock reach every content store.** A new entity that stores query text, result rows, model output or error text joins `ContentStores` in the same change.

## SQL safety

- §1.5 **Every SQL execution path is read-only enforced, defense-in-depth, through one gate.** Do not add a code path that bypasses these checks, even for "trusted" sessions.
  - The order is `ISqlExecutionGate`, then the provider's read-only execution of the gate's own `FinalSql`; Beacon's own features go through `GatedSqlRunner`. A new gate user or provider execute call is listed with its reason in `SqlExecutionPathCoverageTests`.
- §1.15 **Every gate request carries a row-level security context.** It comes from `IRowSecurityResolver` right before the gate; a path that reads a source's rows never states one itself.
- §1.6 **PII detection and row limits stay on.** Both are configurable per project; do not disable them in code or default config without explicit approval. A new surface that returns source rows (recipients, previews, embeds, MCP and AI tools) masks PII with `PiiRowMasker`, on the columns of the SQL that really ran; the exceptions are in `security-sql-gate.md`.
- §1.10 **Parameterize every Dapper / raw SQL query.** Never interpolate user input into SQL strings — even for column or table names, use a whitelist + parameter pattern.

## Audit, logging and prompts

- §1.7 **Audit logging is non-optional.** Every MCP tool invocation goes through `McpAuditService`, including the error path — never short-circuit it.
  - Every security-relevant action records one event through `ISecurityAuditRecorder`, staged in the same unit of work as the change.
  - Events never carry PII or secrets — ids, counts, flags and codes only via `SecurityAuditDetails` (no names, e-mails, external ids, typed sign-in names, IPs, user agents, SQL, questions, comments, tokens, destinations); people go in as `Users.Id`.
  - Never update or delete event rows (the interceptor refuses it; only the retention purge deletes).
- §1.11 **No PII in logs.** User-supplied query text, connection strings, full row payloads, and auth tokens NEVER reach `ILogger`. Log identifiers and counts only. A request is logged by its route pattern (`RequestLogText.Path`; one that matched no route only up to its third segment, `/beacon/api/projects/...`) and a route value only when the route constrains it to an int: other segments can be text a caller wrote; HTTP tracing leaves the pushed-document routes out (`PushedDocumentRequests.IsPushedDocumentRequest`, in the sample's filter and every tracing recipe).
  - A failure is logged as `FailureCodes.Describe(ex)`, never as the exception object (exception argument, template argument or `[LoggerMessage]` parameter), pinned by `ExceptionLogConventionTests`; an unhandled 500 under `/beacon/api` also logs `FailureCodes.StackOf(ex)` (each exception's type and its frames' type and method names, at most 40 frames, never a message or file path).
- §1.17 **Prompt context is data.** Context (schema, values, documentation, stored examples, results) goes into `PromptData.Fence` blocks, a request's own text through `PromptData.Neutralise`. Never put context into a system prompt.

## Sign-in and hosting

- §1.8 **Cookie config.** Never weaken the `Beacon.Auth` cookie flags (`HttpOnly`, `SameSite`, `SecurePolicy`), and keep every sign-in path going through the cookie scheme.
- §1.9 **Middleware order is load-bearing:** `UseAuthentication` → `BeaconAuthenticationMiddleware` → (`HostUserResolverMiddleware`, only with a host user resolver, §1.13) → `UseAuthorization` → `LoginFormAuthMiddleware`. A Beacon credential never authenticates a host route.
- §1.19 **The embed surface is anonymous by design, narrow, and off by default.** Never add a route to its anonymous set, and never return a refusal reason.
- §1.18 **Knowledge sources are off by default, narrow, read-only towards the site, and run as a person.**
  - Every imported document has an audience, and a caller limited to a narrower one than `Project` reaches imported documents and nothing else. A new MCP tool, route or request is refused to such a caller until it is on the allow lists and filters by the resolved audience (`security-document-audience.md`).

## Where the detail is

| Rule | Area | File in `.claude/rules/` |
|------|------|--------------------------|
| §1.1 | Encryption key, TLS, driver options, rotation and disable | `security-connections.md` |
| §1.1, §1.11 | API connector, Databricks and LLM clients: address guard, bounds, logging | `security-outbound-http.md` |
| §1.1 | Approval of data-source and LLM connection changes | `security-change-approvals.md` |
| §1.5, §1.15 | SQL gate, read-only path, row cap, row-level security | `security-sql-gate.md` |
| §1.6 | PII detection, deployment locks, regulated profile | `security-pii-profile.md` |
| §1.7 | Security events, seals, execution log | `security-audit.md` |
| §1.8, §1.9 | Cookie, sessions, password sign-in, middleware order | `security-auth.md` |
| §1.12, §1.17 | Grounding retrieval, prompts, MCP data notice | `security-prompts-grounding.md` |
| §1.13 | Project access of requests, jobs and MCP calls | `security-project-access.md` |
| §1.13 | Functional roles, recipients, the Admin grant | `security-users-roles.md` |
| §1.13 | Identity-provider access mappings, stored grants, OpenID Connect callers, host user resolver | `security-external-access.md` |
| §1.14 | Data migration writes | `security-migration-writes.md` |
| §1.16 | Retention and the content lock | `security-retention.md` |
| §1.18 | Knowledge sources (Confluence, websites, pushed and uploaded documents) | `security-knowledge-sources.md` |
| §1.18, §1.4 | Audience of imported documents and of a caller | `security-document-audience.md` |
| §1.19 | Embed surface | `security-embed.md` |

§1.2, §1.3, §1.4 and §1.10 are complete above.
