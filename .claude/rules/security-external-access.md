---
paths:
  - "src/Beacon.Core/Authorization/ExternalAccess/**"
  - "src/Beacon.Core/Mcp/*Caller*.cs"
  - "src/Beacon.Core/Handlers/{McpSettings,Users}/**"
  - "src/Beacon.Core/Handlers/Projects/Members/**"
  - "src/Beacon.Core/Configuration/{McpCaller,McpOidc}*.cs"
  - "src/Beacon.Core/Mcp/{McpOidc,IMcpHostUserResolver}*.cs"
  - "src/Beacon.Core/Authentication/HostUsers/**"
  - "src/Beacon.Api/Authentication/HostUserResolver*.cs"
  - "src/Beacon.Api/ExternalAccessStartupNote.cs"
  - "src/Beacon.Tests/Unit/{ExternalAccess,HostUsers}/**"
  - "src/Beacon.Tests/Unit/McpOidc*.cs"
---

# Users and callers from outside: access mappings, stored grants, OpenID Connect callers, host user resolver

> §1.13 in detail — what an Entra app role or group writes, and what an Admin may store.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.13 Mappings

- **Identity-provider access mappings** (`Beacon:Mcp:Callers:Users:ManageMembership` Off by default | Additive | Managed, `Users:AccessMappings` per Entra app role or group object id: `GlobalRole` and `Projects`, Viewer or Editor only, checked by `McpCallerOptionsValidator`): `ConfiguredMcpCallerMapper` calls `IExternalAccessReconciler` (Core, `Authorization/ExternalAccess/`, rules in `ExternalAccessPlan`) before it returns a user caller, and a failure refuses the call.
- It writes only rows it marks `Source = IdentityProvider` (`BeaconUserRole.Source`, `ProjectMember.Source`; a manual row is never raised, lowered or removed and an Admin holder is left alone),
  - in one serializable transaction that takes the user's row first,
  - sets a new security stamp in the same save on a role change (never `UserSessionStore.RenewStampAsync`, which would refuse the caller's token),
  - ignores a token issued before `Users.ExternalAccessTokenIssuedAt`,
  - treats a token without its groups claim as Additive,
  - and stages its events by the system actor with `source` = `idp_mapping` and a count.
- It never grants Admin, a functional role or ProjectAdmin.
- The mapped projects join `McpCaller.AllowedProjectIds` only where Beacon manages membership; elsewhere only the global role is written (`ExternalAccessStartupNote`, 9126–9128).

## §1.13 Hand edits

- Hand edits follow `ExternalAccessHandRules`: removing such a member row or role is a 409 while a mapping still names its project or role, unless the removal carries `Force` (`?force=true` / `force`), which only a live Admin may send (`EnsureMayForce`, read through `IBeaconPermissionAccessor`, 403 for anyone else), lifts that rule alone (check, delete predicate, zero-row re-check, protected global roles) and records `forced` on the event — the next reconciliation writes the row again while the token still carries the mapping;
  - a Managed member row's role cannot be changed, an Additive one's can and the row becomes Manual in the same statement.
- A new writer of role or member rows leaves `Source` at Manual.

## §1.13 Stored grants

- **Stored grants:** an Admin (live roles, never a functional permission: `PUT /beacon/api/mcp/settings/callers/grants` with `RequireBeaconAdmin`, re-checked in `UpdateMcpCallerGrantsHandler`) may store further `GroupProjects` and `AccessMappings` entries (`McpCallerGrantRules`: one `AppSettings` row per entry, category `McpCallerGrants`; Viewer or Editor only, existing projects, the configured validator's key rules).
- They only add to the configured ones (project ids together, the higher role), never admit a caller and never replace configuration; every reader of the two maps (`ConfiguredMcpCallerMapper`, `ExternalAccessReconciler`, the hand rules' handlers) takes the merged options from `IMcpCallerGrantsProvider`, never `IOptions<McpCallerOptions>` alone, and a new reader does too.
- A stored entry that cannot be read grants nothing, is counted on the page, and while one exists the reconciler removes nothing (Managed acts as Additive);
  - a store that cannot be read refuses the caller (`grants_unavailable`);
  - a save names the version it loaded (`ExpectedVersion`, the highest history id of a grant entry; stale → 409) and writes its history rows and one `settings.mcp_caller_grants_changed` event (counts and project ids, never a key) in one `SaveWithEventsAsync`.

## §1.13 Callers of another OpenID Connect provider

- **Callers of another OpenID Connect provider** (`McpOidcOptions`: `Beacon:Mcp:Callers:Oidc` with `AddMcpOidcCallers()`, or the gateway's `Oidc(...)`; off unless configured, exclusive with Entra's `AllowedTenants`/`Systems` and `Entra(...)`, an Entra authority refused): `McpOidcTokenRules.Judge` is the one set of token rules of both mappers — exact issuer and audience, access-token proof (`typ: at+jwt`, carried by `ValidatedTokenIdentity`, or `AccessTokenClaim`), one subject, never a client's own token, every `RequiredScopes` entry, a listed client unless `AllowAnyClient`. Roles and groups are read only from the configured `RolesClaim`/`GroupsClaim`. The signing keys come from the authority's discovery document (`JwtValidationOptions.Authority`, `OpenIdMetadata`: https only, exact issuer) inside `JwksSigningKeyCache`, never a shared secret, and `JwtAuthenticationOptions.RestrictToMcp` refuses these tokens outside `/beacon/mcp`. `Beacon:PublicBaseUrl` is required, so the discovery documents never repeat the Host header. A provisioned user is keyed as single sign-on keys it (subject and issuer), an unverified e-mail left out.

## §1.13 Host user resolver

- **Host user resolver** (`IBeaconHostUserResolver`, `Authentication/HostUsers/`, off unless the host calls `AddHostUserResolver`; `HostUserResolverStartupCheck` refuses it without `HostOwnsSignIn` and `UseBeaconAuthentication`, and in the gateway; `BeaconWorkerHost.Refuse` in a worker): `HostUserResolverMiddleware`, right after `BeaconAuthenticationMiddleware`, asks it about every session on a Beacon route (never a request Beacon's own API-key or bearer step authenticated, told by the recorded result, never by a claim or scheme name), and `HostUserSynchronizer` creates or updates the stored user in one serializable transaction by the system actor (`source` = `host_resolver`, ids and counts only), with a new security stamp on a role, name, e-mail or enabled change. `null` is 403 and disables the user (keys revoked, `Users.HostDisabledTime` set); a failure is 503, changes nothing and is never cached. It writes and removes only role rows marked `Source = Host` (`HostUserRolePlan`), enables only a user it disabled itself (a person's enable or disable clears the mark), never touches an archived or internal user or one a token created (`IdentityProvider` `entra:…` or an issuer address: refused, `other_identity_provider`, never merged) and never disables a super admin. Admin and functional roles need `AllowAdminRole` / `AllowFunctionalRoles` (off by default); under `CoversAdminRoleGrants` it adds Admin to nobody, whatever the option says; it never gives a custom role, ProjectAdmin or a membership. Removing a Host row by hand is a 409 while a resolver is registered, unless `Force` by a live Admin. The session goes on with the stored roles in place of the host's role claims.
- User guide: `docs/site/src/content/docs/security/user-management.md`.
