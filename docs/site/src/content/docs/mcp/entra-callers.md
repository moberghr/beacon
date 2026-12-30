---
title: Entra ID callers on MCP
description: Let an agent platform call Beacon's MCP endpoint with Microsoft Entra ID tokens, either on behalf of a user or as a system identity, with projects and scope decided by Beacon configuration.
---

Besides [API keys](/security/api-keys/), the [MCP server](/mcp/server/) at `/beacon/mcp` accepts **Microsoft Entra ID bearer tokens**. This is how an agent platform calls a Beacon that is embedded in a host application. It supports two modes, and both are first-class:

| Mode | Token | Identified by |
|------|-------|---------------|
| **User** | A delegated token issued on behalf of the user (it carries `scp`) | The user's `oid`, plus `roles` and `groups` |
| **System** | An app-only token from the client-credentials flow (`idtyp=app`, or no `scp` + `roles` + `oid == sub`) | The calling app's `azp` / `appid` |
| **System** (service user) | A token for a dedicated Entra service user | The service user's `oid` |

The token only proves **who** is calling. **What** the caller may do (which projects, and which scope) comes from Beacon configuration. A token cannot grant itself projects or a scope: any `allowed_projects`, `scope`, `auth_method`, `api_key_id` or `caller_*` claim inside the token is discarded.

Your people sign in with another OpenID Connect provider? See [OpenID Connect callers](/mcp/oidc-callers/).

## How a call is resolved

1. The bearer token is validated (signature against the JWKS endpoint, issuer, audience and lifetime). The JWKS is
   cached: it is fetched once and refreshed hourly (`Validation.JwksRefreshInterval`), or earlier (at most once every 5 minutes) when a token is
   signed with a key id the cached set does not hold (key rotation). A failed refresh keeps the last good keys for at
   most 24 hours (`Validation.JwksMaximumStaleness`) after the last successful fetch; after that, bearer requests answer `503` until a fetch succeeds.
2. On `/beacon/mcp`, Beacon passes the validated claims to `IMcpCallerMapper`. The default `ConfiguredMcpCallerMapper`
   first rejects the token unless:
   - its `tid` is one of `AllowedTenants` (a token without `tid` is rejected);
   - its `aud` is one of the bearer audiences Beacon validates (checked again here, as defense in depth);
   - it is an **access token** of a known kind (see [Token classification](#token-classification)); ID tokens and
     tokens that cannot be classified are rejected.

   It then checks, in this order:
   1. A configured **system** whose `ObjectId` equals the token's `oid` (a service user or a service principal).
   2. A configured **system** whose `ClientId` equals `azp`/`appid`, but **only for app-only tokens**. A delegated user token (or an ID token) issued to the same app also carries its `azp`, so it never matches a `ClientId` system.
   3. **User mode**, for delegated tokens, when it is enabled and the caller has one of the required roles or groups
      (or `AllowAnyTenantUser` is set).
3. A matched caller gets the Beacon claims that API keys already use: `allowed_projects`, `scope` (`Read` or `Execute`), and the Beacon user id as the name identifier when the user is provisioned. It also gets `caller_kind` and `caller_hash`.
   A token of a provisioned user issued before that user's last **sign out everywhere** (its `iat`, with no
   clock-skew allowance) is refused with `401`; the mapping holds the user's sign-out time for up to a minute. After
   a sign-out everywhere the client must obtain a new token, and an identity provider whose clock runs behind
   Beacon's can have tokens it issues right after the sign-out refused for as long as that lag.
4. The route's Execute-scope policy then applies to JWT callers exactly as it does to API keys. **`Read` callers and unknown callers get `403`**, and `Execute` callers pass.

A caller that is neither a configured system nor an accepted user is **unknown**. It gets no projects and no scope, and it is rejected. This fails closed.

The mapped principal carries `auth_method=mcp_caller`, so the Execute-scope rules for scoped callers apply to it as they do to API keys. A browser session (cookie or SSO, Beacon's or the host's) is not a scoped caller and is refused on `/beacon/mcp` with `403`; browsers use the [MCP Playground](/mcp/server/#mcp-playground).

### Why a caller was refused

The client is never told why: it gets the `403`. The reason goes to the log and to the security audit trail.

- **Log:** event `9129` (`McpCallerRefused`) with the reason code, the caller's keyed hash and the token's tenant id. The first refusal for a reason in a minute is a Warning, the rest Information.
- **Audit trail:** `auth.mcp_caller_refused` with the same reason code and the caller's keyed hash, at most 60 a minute per instance.

| Reason | What to check |
|---|---|
| `tenant_not_allowed` | The token's `tid` is missing or not in `AllowedTenants`. |
| `audience_not_allowed` | The token's `aud` is not one of the bearer audiences Beacon validates. |
| `subject_missing` | The token has no `oid`, `azp`/`appid` or `sub`, or a user token has no `oid`. |
| `not_access_token` | An ID token, or a token that cannot be classified (see [Token classification](#token-classification)). |
| `system_not_configured` | An app-only token whose client or object id is not in `Systems`. |
| `user_callers_off` | A user token while `Users:Enabled` is off. |
| `role_or_group_missing` | The user holds none of `RequiredRoles` or `RequiredGroups`. |
| `provisioning_refused` | No Beacon user could be found or created for the caller. |
| `access_reconciler_missing`, `access_not_updated` | `ManageMembership` is on and the user's roles and memberships could not be brought up to date. |
| `grants_unavailable` | The grants stored in Beacon could not be read (the database was unreachable), so the caller's projects are not known. The next call tries again. |

What is configured is shown, read only, on **MCP → Settings → Callers** to an Auditor or a SecurityAdmin (`GET /beacon/api/mcp/settings/callers`): the bearer issuers and audiences, the allowed tenants, the user rules, the mappings and the systems. Host claims are shown by type only. Nothing there can be changed through Beacon.

### What a caller reaches

The configured projects are what a caller is mapped to. What it reaches in them is decided on every call by Beacon's [project access](/security/authorization/#project-access), as for API keys and signed-in users:

| Caller | Reaches |
|--------|---------|
| System | its configured projects, restricted or not |
| User with a Beacon user (`AutoProvision`) | its configured projects within its Beacon user's access: open projects, and a restricted project only while the user is a member of it, at the lower of its membership role and its Beacon roles |
| User with a disabled or archived Beacon user | nothing |
| User without a Beacon user (user management off, or `AutoProvision` off) | its configured **open** projects only |

A membership granted or revoked, a project restricted, or a user disabled takes effect on the caller's next call. Provisioned users get no membership automatically: add them as members of the restricted projects they are configured for (`DefaultRoleName` gives them their global role, `Viewer` by default).

What a user caller with a Beacon user may **do** in a project follows that user's role there, capped by the caller's scope: the catalog tools (`get_context`, `search`, `get_documentation`, `get_query_context`) need Read; `ask`, `query`, `dry_run` and `feedback` work ad hoc and need an Editor role there: the user's global role Editor or above and, in a restricted project, an Editor membership (or project admin). A user provisioned with the default `Viewer` role therefore reads the catalog and runs saved-query tools, but its SQL tools answer "Access denied: you may read project N but not run ad-hoc queries in it." (audited). Raise `DefaultRoleName`, or the user's role, to let it run SQL. System callers, and user callers without a Beacon user, are capped by their scope only (`Execute`: SQL tools allowed).

Provisioning therefore changes what the same person can do. A user caller **without** a Beacon user acts within its configured open projects with the SQL tools (its `Execute` scope allows them); once provisioned, it gets its stored role instead. With the default `Viewer`, this is the catalog only. Both are in the administrator's hands: the caller configuration (its projects and scope) decides the first, `DefaultRoleName` and the user's roles the second. When user callers are configured and `DefaultRoleName` is `Viewer`, Beacon logs this once at startup (Information).

Other routes (`/beacon/api/*`) accept a bearer token only when it names an **existing, enabled, external Beacon
user** by its subject (`sub`) and issuer, or a pre-registered user's subject when only one issuer is configured. A user
that MCP user provisioning created (keyed on `oid` within the tenant) gets **no** REST session from a token. The
session is that user, with the user's **Beacon roles**; no token claim (roles included) reaches it. Any other token gets
`401` with `WWW-Authenticate: Bearer error="invalid_token"`. A configured system identity therefore reaches only
`/beacon/mcp`, where its projects and scope apply.

On `/beacon/mcp` the principal carries only the caller's name, e-mail and display name from the token, plus what the
mapper decides: token roles, groups, `beacon:*` claims and the token's own subject never reach it. Until first-run
setup has created the super admin, `AutoProvision` creates no user and such a caller is rejected.

### Token classification

"No `scp`" alone does not make a token app-only: an ID token, or any other token without `scp`, carries the
requesting app's `azp` too and would otherwise be taken for that app's system identity. The mapper therefore needs a
positive signal:

| Token | Classified as |
|-------|---------------|
| Has `nonce` | ID token → **rejected** |
| `idtyp = app` and no `scp` | App-only |
| `idtyp = app` and `scp` | Contradictory → **rejected** |
| Has `scp` | Delegated (user) |
| No `scp`, has `roles`, and `oid == sub` (a service principal's own token) | App-only |
| Anything else (e.g. neither `scp` nor `roles`) | **Rejected** |

**Entra app registration requirement.** For every system that calls with the client-credentials flow, either add the
optional access-token claim **`idtyp`** to Beacon's app registration (Token configuration → Add optional claim →
Access → `idtyp`; recommended), or assign the calling app at least one **app role** on Beacon's app registration so
its tokens carry `roles`. A client-credentials token with neither is rejected.

## Configuration

Bearer JWT validation has to be on. In the sample host, turn it on by setting `Beacon:Authentication:Oidc:Enabled` and `Beacon:Authentication:Oidc:McpJwksEndpoint`; the sample then validates the issuer against the OIDC `Authority` and the audience against the OIDC `ClientId`, which may not match the v1/v2 issuer and audience pairs Entra puts in its tokens. A host that configures `Callers` usually sets `ValidIssuers` and `ValidAudiences` itself, as below. In your own host, call `AddBeaconJwtAuthentication(x => { x.EnableBearerAuthentication = true; ... })` and `app.UseBeaconJwtBearerAuthentication()`. The token audience must be Beacon's app registration.

**Issuer and audience are mandatory once any caller is configured.** Entra's JWKS signs tokens for every tenant and
every resource, so a valid signature proves nothing about who the token is for. When `Users:Enabled` is on or any
`Systems` entry exists, the host refuses to start unless bearer JWT authentication is enabled, `Validation.ValidIssuer`
(or `ValidIssuers`) and `Validation.ValidAudience` (or `ValidAudiences`) are set, and `ValidateIssuer` /
`ValidateAudience` are left on:

```csharp
builder.Services.AddBeaconJwtAuthentication(x =>
{
    x.EnableBearerAuthentication = true;
    x.Validation.JwksEndpoint = "https://login.microsoftonline.com/<tenant-id>/discovery/v2.0/keys";
    x.Validation.ValidIssuers =
    [
        "https://login.microsoftonline.com/<tenant-id>/v2.0",   // v2 access tokens
        "https://sts.windows.net/<tenant-id>/"                  // v1 access tokens
    ];
    x.Validation.ValidAudiences = ["api://<beacon-app-client-id>", "<beacon-app-client-id>"];
});
```

The callers are configured under `Beacon:Mcp:Callers`:

```jsonc
{
  "Beacon": {
    "Mcp": {
      "Callers": {
        "AllowedTenants": ["<entra-tenant-id>"],          // required once any caller is configured
        "Users": {
          "Enabled": true,
          "RequiredRoles": ["Beacon.Mcp.User"],          // any-of, combined with RequiredGroups
          "RequiredGroups": ["<entra-group-object-id>"],  // empty + empty fails startup...
          "AllowAnyTenantUser": false,                   // ...unless this is set to true explicitly
          "ProjectIds": [1],                             // granted to every accepted user
          "GroupProjects": {                             // group id or app role -> more projects (additive)
            "<entra-group-object-id>": [2, 3],
            "Beacon.Finance": [4]
          },
          "Scope": "Execute",                            // Read | Execute
          "AutoProvision": true,                         // find or create a Beacon user keyed on oid
          "DefaultRoleName": "Viewer"                    // global role for a newly provisioned user
        },
        "Systems": [
          {
            "Name": "agent-platform",
            "ClientId": "<agent-platform-app-client-id>", // app-only token (azp / appid)
            "ProjectIds": [1, 2],
            "Scope": "Execute",
            "HostClaims": [ { "Type": "permission", "Value": "ViewReports" } ]
          },
          {
            "Name": "routine-runner",
            "ObjectId": "<service-user-object-id>",      // dedicated Entra service user (oid)
            "ProjectIds": [2],
            "Scope": "Execute"
          }
        ]
      }
    }
  }
}
```

| Setting | Default | Meaning |
|---------|---------|---------|
| `AllowedTenants` | empty | Entra tenant ids (`tid`) whose tokens may be mapped. **Required and non-empty** once `Users:Enabled` is on or any system is configured |
| `Users:Enabled` | `false` | Accept delegated user tokens at all |
| `Users:RequiredRoles` / `RequiredGroups` | empty | Any-of across both lists. Both empty fails startup unless `AllowAnyTenantUser` is `true` |
| `Users:AllowAnyTenantUser` | `false` | Explicit opt-in to admit **every** user of the allowed tenants when no role or group is required |
| `Users:ProjectIds` | empty | Projects every accepted user is configured for; a restricted one is reached only by its members (see [What a caller reaches](#what-a-caller-reaches)) |
| `Users:GroupProjects` | empty | Additional configured projects per group object id or app role, added together |
| `Users:HostClaimMappings` | empty | Host claims per app role or group object id a user caller holds, added together. Opt-in; used only by [endpoint tools](/mcp/host-endpoint-tools/#host-permissions-from-entra-roles-and-groups), never by Beacon's own access checks. A key cannot contain `:` |
| `Users:ManageMembership` | `Off` | `Off`, `Additive` or `Managed`: whether `Users:AccessMappings` write Beacon roles and project memberships (see [Roles and project membership from Entra](#roles-and-project-membership-from-entra)). Needs `AutoProvision` |
| `Users:AccessMappings` | empty | Per app role or group object id: a `GlobalRole` (`Viewer` or `Editor`) and `Projects` (project id → `Viewer` or `Editor`). Checked at startup in every mode, applied only while `ManageMembership` is on. A key cannot contain `:` |
| `Users:Scope` | `Execute` | `Read` callers cannot reach `/beacon/mcp` |
| `Users:MaxDocumentAudience` | `Project` | The highest document audience every Entra user is served: `Project`, `SignedIn` or `Public` (see [Callers that are served documents only](#callers-that-are-served-documents-only)). A system entry has its own `MaxDocumentAudience` |
| `Users:AutoProvision` | `true` | Create or find a Beacon user (`ExternalId` = `oid`, provider `entra:{tid}`) so audit rows carry a user and project memberships apply. A disabled or archived Beacon user is rejected; within the one minute a caller's user is cached, its calls reach no project instead. This needs user management to be enabled; without it the caller is accepted with no Beacon user |
| `Systems[]:ClientId` / `ObjectId` | none | **Set exactly one per entry.** The host refuses to start otherwise |
| `Systems[]:HostClaims` | empty | The permission set this identity gets inside the host application. It is carried on the caller for in-process API dispatch |

Validation runs at startup. A system entry with both `ClientId` and `ObjectId`, or with neither, a duplicate name, or a non-positive project id, stops the host with a message that names the entry. So do, once any caller is configured: an empty `AllowedTenants`, bearer validation without issuer or audience, and user mode with no role or group requirement and no `AllowAnyTenantUser`. With user mode and `AutoProvision` on, `DefaultRoleName` must be set and must not be the Admin role or the role of a functional permission (every provisioned user would administer Beacon).

With `AutoProvision`, two first requests from the same new user can race to create the Beacon user; the loser
re-reads the row the winner created instead of failing.

:::caution[Group overage]
Entra leaves out the `groups` claim when a user belongs to more than about 200 groups (the "overage" case). For large tenants, prefer **app roles** in `RequiredRoles` and `GroupProjects`, or assign the groups to the app registration so the token only lists relevant groups.
:::

### Callers that are served documents only

`Beacon:Mcp:Callers:Users:MaxDocumentAudience`, one value for all Entra users, and `MaxDocumentAudience` on a
`Systems` entry limit what a caller is served. `Project` (default) changes nothing. `SignedIn` and `Public` serve
imported documents of that audience and nothing else: the tools `search`, `get_documentation` and `get_context`, no SQL,
no generated documentation, no saved-query or endpoint tools. It is the same limit as on an
[API key](/security/api-keys/#keys-that-are-served-documents-only). A value that is none of the three stops the host at
startup, and nothing in the token can set or widen it.

The limit holds on the REST API too. A bearer token on `/beacon/api` gets the value for users, or that of the `Systems`
entry it matches when that one is narrower: a service user with a Beacon account and an entry limited to `Public` is served
public documents only on both. The value for users also caps what your own `IMcpCallerMapper` or the MCP gateway decides for
a user.

If your own mapper decides a caller's audience, implement `GetMaxDocumentAudienceAsync` too: `/beacon/api` asks only that
member, never `MapAsync`. See [Limiting the audience in your own mapper](#limiting-the-audience-in-your-own-mapper).

:::caution[Not a limit on browser sessions]
By design, someone who signs in to Beacon in the browser, with single sign-on or a password, is always served the
whole project, within what their roles and projects allow. An Entra user limited to `Public` with a token still reads
everything their Beacon user may read there. To keep a person out of a project, use roles and project membership.
:::

:::caution[Before you go back to an earlier version]
A Beacon version without document audiences ignores `MaxDocumentAudience` and serves a limited caller with its full scope or
roles in its projects. Before you go back:

- **On `/beacon/mcp`:** remove the limited `Systems` entries, and set `Users:Enabled` to `false` if the value for users is
  limited.
- **On `/beacon/api`:** these settings do not close it, because a token there acts as its Beacon user. Disable the Beacon
  user of each limited caller, or turn bearer authentication off (`EnableBearerAuthentication`).
:::

## Roles and project membership from Entra

By default a mapped user gets the default role on its first call and reaches a restricted project only after
someone adds it as a member by hand. With `Users:ManageMembership` on, the app roles and groups in the caller's
token write the Beacon role and the project memberships instead, so access is assigned in Entra.

```json
"Users": {
  "Enabled": true,
  "RequiredRoles": ["Beacon.Users"],
  "ManageMembership": "Managed",
  "AccessMappings": {
    "Beacon.Editors": { "GlobalRole": "Editor" },
    "Sales.Analysts": { "Projects": { "7": "Editor", "8": "Viewer" } },
    "9f1c2d3e-0000-0000-0000-000000000001": { "Projects": { "12": "Viewer" } }
  }
}
```

A key is an app role value or a group object id, compared without regard to case. A caller holding several keys gets the
highest global role among them and, per project, the highest project role.

| Mode | Adds and raises | Lowers and removes |
|------|-----------------|--------------------|
| `Off` (default) | No. The mappings are not read | No |
| `Additive` | Yes | No. What a mapping gave stays until someone removes it by hand |
| `Managed` | Yes | Yes, but only the role rows and memberships a mapping created |

What it does and does not touch:

- **Only what it wrote.** Every role and membership records where it came from. A role or membership added
  by hand is never raised, lowered or removed, in either mode, and no mapped membership is added beside a
  manual one for the same project.
- **Viewer and Editor only.** A mapping never grants the Admin role, a functional role or `ProjectAdmin`;
  startup refuses such a mapping. A user who holds the Admin role is left alone entirely.
- **The default role is the floor.** The role a user got when it was provisioned is a manual role, so
  `Managed` never takes it away.
- **Applied before the call is answered.** A changed set of roles and groups is written before the caller is
  returned, so a role removed in Entra stops working on the first call that carries a token without it. An
  unchanged caller costs no database work for five minutes. If the write fails the call is refused. A token
  without a readable `iat` (Entra always sends one) is refused while access mappings are on: it cannot be
  ordered against the last token applied.
- **An older token changes nothing.** A token issued before the last one applied for the user cannot grant
  back what the newer one removed.
- **Group overage.** A token without its `groups` claim cannot show that a group was left, so for that call
  `Managed` behaves as `Additive`. Prefer app roles in large tenants. A token with no `groups` claim and no
  overage marker reads as a user in no group: emit the `groups` claim from the app registration before you
  map groups, or `Managed` removes what a group mapping gave.
- **A role change signs the user out** of its Beacon browser sessions, as a role change by an administrator
  does. The token that caused the change keeps working.
- **The mapped projects are added to the caller's project list**, so a mapping alone is enough to reach a
  project; `ProjectIds` and `GroupProjects` need not repeat it.

In the UI such rows carry an **Entra** marker. While a mapping still names the project or role, removing the
row by hand is refused (409): the caller's next call would write it again, so remove the role or group in
Entra, or the mapping. In `Managed` mode the project role of such a membership cannot be changed by hand
either. In `Additive` mode it can, and the row becomes a manual one.

An Admin can still remove such a row with **Remove anyway** (`DELETE /beacon/api/projects/{id}/members/{userId}?force=true`,
or `force: true` on `PUT /beacon/api/users/{id}/roles`); anyone else sending the force is refused (403). It is meant for a
row a mapping can no longer remove, such as one left behind while the user's token carries no `groups` claim (group
overage). It is not a way to take access away: if the user's token still carries the mapped role or group, the next
reconciliation writes the row again. The removal is audited like any other, with `forced` = `true` on its event.

Every write is a security audit event (`identity.roles_changed`, `access.member_added`,
`access.member_role_changed`, `access.member_removed`) by the system actor, with `source` =
`idp_mapping` and the count of matched mappings; never an Entra app role value, a group id or a name.

:::caution[Before turning on Managed]
- App roles are per resource app. If Beacon accepts more than one audience, tokens for different audiences
  can carry different roles and make managed rows come and go. Beacon warns about this at startup; accept one
  resource app's audiences or map groups.
- If the removed role was the Editor role of a project's only project admin, the removal is still applied.
  It is logged as a Warning and counted in the event (`projectsWithoutAdmin`); an Admin can still manage the
  project.
- Where the host supplies project membership itself, or user management is off, only `GlobalRole` is
  applied and the `Projects` part writes nothing. Beacon warns about this at startup.
- A host that replaces the caller mapper does not get this: the mappings are read by the built-in mapper.
:::

## Grants stored in Beacon

`Users:GroupProjects` and `Users:AccessMappings` can also be extended in Beacon itself, on **MCP → Settings → Callers**, without a deployment. An Admin adds entries there; everything else under `Beacon:Mcp:Callers` (tenants, required roles and groups, systems, `ProjectIds`, `ManageMembership`, host claims) stays deployment configuration.

- **Stored grants only add.** The configured entries always stay in force and are shown read only. When a key is in both, its holders get the project ids of both and, for the global role and for each project, the higher of Viewer and Editor. Keys are compared without regard to case.
- **They cannot admit anyone.** A stored grant gives projects or roles to a caller the deployment already admits; it never changes who is admitted.
- **Only an Admin saves them**, checked against the live roles. A SecurityAdmin or an Auditor can read them. A grant gives project data and global roles, which no functional permission gives, so a SecurityAdmin cannot save one.
- **Same limits as the configuration:** Viewer or Editor only, never Admin, a functional role or ProjectAdmin. A key is an app role value or a group object id, at most 160 characters, without `:`. Every named project must exist. At most 200 entries per list.
- **Access mappings still need `ManageMembership`.** While it is `Off` a stored mapping writes nothing, like a configured one. Under `Managed`, removing a stored mapping removes the roles and memberships it gave at each user's next call, unless another mapping still gives them.
- **Hand edits follow them too:** a member row or global role a stored mapping names cannot be removed by hand while the mapping stands (`409`).

A save takes effect at once on the instance that handled it and within about a minute on the others, a removal included: until then another instance still serves a grant that was just removed. A caller is reconciled against the new mappings at its next call. The editor saves the whole list, so a save names the version it loaded: when someone else saved in between it is refused (`409`) and the page loads the current grants. Every changed entry is kept in the settings history with its value before and after, and the save records one `settings.mcp_caller_grants_changed` security event with counts and project ids, never an app role value or a group id. A stored entry Beacon cannot read grants nothing: it is logged as a warning, the page says how many there are, and saving the grants removes it. While one is unreadable, `Managed` removes nothing (it behaves as `Additive`), so an unreadable mapping never takes access away.

The routes are `GET` and `PUT /beacon/api/mcp/settings/callers/grants`; the `PUT` replaces the stored grants as a whole. They are not served in gateway mode.

## Connect Claude (claude.ai / Claude Desktop custom connector)

Claude's custom connectors connect by URL and sign the user in with OAuth. Beacon does not run an OAuth server here:
Claude gets a delegated **Entra** token for the user and calls `/beacon/mcp` with it, and Beacon validates the token
and maps the user like any other [user-mode caller](#how-a-call-is-resolved). Claude learns where to sign in from
Beacon's [discovery documents](/mcp/server/#discovery-endpoints):

1. `POST /beacon/mcp` without a token answers `401` with `WWW-Authenticate: Bearer resource_metadata="https://<host>/.well-known/oauth-protected-resource"`.
2. That document names the authorization server (`authorization_servers[0]`, the Entra v2 issuer), the scopes to request
   (`scopes_supported`) and the resource (`resource`, the canonical `https://<host>/beacon/mcp` URL).
3. Claude reads Entra's metadata at `https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration`,
   signs the user in, and requests a token for those scopes, sending the resource URL as the RFC 8707 `resource`
   parameter.

By default the document lists Beacon's internal scope name (`Execute`) and no authorization server unless
Beacon's own OIDC login is on. Neither is something Entra understands. Configure it under
`Beacon:Mcp:ProtectedResource`.

### 1. The API app registration

This is the app registration whose tokens Beacon validates (`Validation.ValidAudiences`). In an embedded setup, usually
the host's API registration.

- **Manifest:** set `api.requestedAccessTokenVersion` to `2` (`accessTokenAcceptedVersion: 2` in the older AAD Graph
  manifest format). Do this first: Entra only lets a v2 app register an HTTPS Application ID URI.
- **Expose an API → Application ID URI:** keep `api://<api-client-id>` and **add the exact MCP URL**,
  `https://<host>/beacon/mcp`, to `identifierUris`. MCP clients send that URL as the `resource` parameter, and Entra
  does *not* ignore it: it must match one of the app's Application ID URIs character for character (no trailing
  slash), or the token request fails with `AADSTS9010010`. Entra may require the host name to be a verified domain of
  the tenant before it accepts an HTTPS Application ID URI.
- **Expose an API → Add a scope:** `mcp.access` (delegated; admins and users, or admins only). Clients request it fully
  qualified, `api://<api-client-id>/mcp.access`. The scope and the `resource` must belong to the same app registration.
- **App roles** (recommended): e.g. `Beacon.Mcp.User`, assigned to the users or groups who may use the connector, and
  listed in `Users:RequiredRoles`.

The token Claude receives is a v2 access token: `iss` is `https://login.microsoftonline.com/<tenant-id>/v2.0`, `aud`
is the API's **client id GUID** (not the `api://` URI and not the MCP URL), and `scp` is `mcp.access`. Keep both audience
forms in `ValidAudiences` so v1 callers of the same API keep working.

### 2. A client app registration for Claude

Entra has no Dynamic Client Registration, so Claude cannot register itself. Create a separate registration for it:

- **Authentication → Add a platform → Web**, redirect URI `https://claude.ai/api/mcp/auth_callback`.
- **Certificates & secrets:** create a client secret (it is a confidential client). Note its expiry. The connector
  stops working when it expires.
- **API permissions → Add a permission → APIs my organization uses →** the API registration → **Delegated** →
  `mcp.access`, then **Grant admin consent** for the tenant.

### 3. Beacon configuration

```csharp
builder.Services.AddBeaconJwtAuthentication(x =>
{
    x.EnableBearerAuthentication = true;
    x.Validation.JwksEndpoint = "https://login.microsoftonline.com/<tenant-id>/discovery/v2.0/keys";
    x.Validation.ValidIssuers = ["https://login.microsoftonline.com/<tenant-id>/v2.0"];
    x.Validation.ValidAudiences = ["<api-client-id>", "api://<api-client-id>"];
});
```

```jsonc
{
  "Beacon": {
    "PublicBaseUrl": "https://<host>",                  // resource = https://<host>/beacon/mcp
    "Mcp": {
      "ProtectedResource": {
        "AuthorizationServers": ["https://login.microsoftonline.com/<tenant-id>/v2.0"],
        // or, instead of listing it: "DeriveAuthorizationServerFromJwtIssuer": true
        "ScopesSupported": ["api://<api-client-id>/mcp.access"]
      },
      "Callers": {
        "AllowedTenants": ["<tenant-id>"],
        "Users": { "Enabled": true, "RequiredRoles": ["Beacon.Mcp.User"], "ProjectIds": [1] }
      }
    }
  }
}
```

| Setting (`Beacon:Mcp:ProtectedResource`) | Default | Meaning |
|---------|---------|---------|
| `AuthorizationServers` | empty | Issuers published as `authorization_servers`, verbatim and in order (clients use the first). Use the **v2** issuer: it equals the `issuer` in Entra's v2 metadata and the `iss` of the tokens. Wins over everything below |
| `DeriveAuthorizationServerFromJwtIssuer` | `false` | With no explicit list, publish the bearer JWT issuer (`Validation.ValidIssuer(s)`). With several, the one ending in `/v2.0` is chosen; templated issuers (`{tenantid}`) are skipped |
| `ScopesSupported` | empty | Scopes published in `scopes_supported` (and the server card) instead of `Execute` |
| `ResourceName` | empty | The `resource_name` clients show (and the server card's `name`, the server name at `initialize`); empty publishes `Beacon MCP` |
| `ResourceDocumentation` | empty | The `resource_documentation` URL (and the server card's `documentation`), https; empty publishes Beacon's MCP docs |

With none of these set the document lists Beacon's OIDC authority when SSO is on, and the `Execute` scope. An explicit authorization server without `ScopesSupported`, or derivation with no usable
issuer, is logged as a warning at startup. The `WWW-Authenticate` challenge, the `resource` in the metadata and the
server card's `endpoint` and `resource_metadata` all derive from the same `PublicBaseUrl` (or the forwarded request
host when it is unset), so they always agree.

### 4. Add the connector in Claude

:::caution[Verify against Anthropic's current connector docs]
This repository cannot test Claude's UI, so the steps below are a best reading of it at the time of writing. Check
Anthropic's current custom-connector documentation for menu names, the redirect URI, and plan or admin requirements.
:::

- In claude.ai, **Settings → Connectors → Add custom connector** (an organization owner may have to add it for the
  organization first). Enter the server URL, `https://<host>/beacon/mcp`.
- Open **Advanced settings** and enter the **OAuth Client ID** and **OAuth Client Secret** of the Claude client
  registration from step 2.
- Connect. Claude opens the Entra sign-in, the user consents (or admin consent already covers it), and the tools appear.
  Claude Desktop uses the connectors of the signed-in claude.ai account.

Things to check when the connection fails, none of which Beacon can see:

- **PKCE advertisement.** Entra's metadata does not publish `code_challenge_methods_supported`, although Entra supports
  PKCE (`S256`). The MCP authorization spec tells clients to refuse an authorization server that does not advertise
  it; whether Claude enforces that for Entra is for Anthropic's docs to say.
- **Refresh tokens.** If Claude asks the user to sign in again every hour, add `offline_access` to `ScopesSupported`
  (clients request the listed scopes verbatim).
- **`AADSTS9010010`**: the `resource` URL Claude sent is not an Application ID URI of the API registration, or a
  requested scope belongs to another registration. Compare the `resource` in
  `/.well-known/oauth-protected-resource` with the registration's `identifierUris`.
- **`401` with `error="invalid_token"`**: Beacon rejected the token: check `iss`/`aud` against `ValidIssuers` /
  `ValidAudiences` (a v2 token's `aud` is the client id GUID), or the user was signed out everywhere after the token was issued (get a
  new token). A malformed bearer value gets the same `401`, never a `500`.
- **`403`**: the token is valid but the user is not an accepted caller (`Users:Enabled`, `RequiredRoles` /
  `RequiredGroups`, `AllowedTenants`).
- **`503` with `Retry-After`**: Beacon could not fetch the Entra JWKS and has no usable keys (none cached, or the last
  good set is more than 24 hours old). After a failed fetch, the next one is tried 30 seconds later.

## Audit and privacy

Every MCP tool call writes an audit row, as before. For a JWT caller, the row also records:

- `CallerKind`: `User` or `System`.
- `CallerHash`: the lowercase hex HMAC-SHA256 of `{tid}:{subject}`, where the subject is the token's `oid`, else its `azp` / `appid`, else its `sub`. It is stable per identity and never the raw value. The HMAC key is derived for this purpose only from `Beacon:Mcp:CallerHashKey` when it is set, else from `Beacon:EncryptionKey`, so someone who holds the tenant's list of `oid`s cannot reverse the hashes. Without `CallerHashKey`, changing the encryption key changes every caller's hash, so rows written before and after the change no longer group together: before changing the encryption key, set `Beacon:Mcp:CallerHashKey` (a secret) to the key in use now, and the hashes stay the same (see [Configuration → Replacing the Key](/getting-started/configuration/#replacing-the-key)).
- `UserId`: the provisioned Beacon user, in user mode.

Logs carry only the caller hash, never the raw `oid`, email or token.

## Replacing the mapper

A host can replace the default mapping. For example, it can map an Entra user to its own admin user and permission set. To do this, register an `IMcpCallerMapper` before `AddBeaconServices`, which registers the default with `TryAdd`, or replace the registration afterwards:

```csharp
builder.Services.AddScoped<IMcpCallerMapper, AcmeMcpCallerMapper>();
```

The mapper receives the raw token claims (`oid`, `tid`, `groups`, and so on) and returns an `McpCaller`, or `null` to reject the caller. `ConfiguredMcpCallerMapper` is public, so a custom mapper can delegate to it and adjust the result. Inject `McpCallerSubjectHasher`, which `AddBeaconServices` registers as a singleton, to produce the same audit hash.

`McpCaller.MaxDocumentAudience` is `Project` unless your mapper sets it. For a user, `Users:MaxDocumentAudience` still
caps it. Nothing caps a system caller of your own mapper, by design: set `MaxDocumentAudience` on each one that should be
[served documents only](#callers-that-are-served-documents-only). A value that is not a defined audience counts as `Public`.

### Limiting the audience in your own mapper

`MapAsync` runs on `/beacon/mcp` only, because it may provision a user or change memberships, which a REST read must not
start. `/beacon/api` asks the mapper one question instead: the highest document audience of the token.

```csharp
public sealed class AcmeMcpCallerMapper(ConfiguredMcpCallerMapper inner) : IMcpCallerMapper
{
    public async Task<McpCaller?> MapAsync(ClaimsPrincipal jwtPrincipal, CancellationToken cancellationToken)
    {
        var caller = await inner.MapAsync(jwtPrincipal, cancellationToken);
        if (caller == null || !IsLimited(jwtPrincipal))
        {
            return caller;
        }

        return caller with { MaxDocumentAudience = DocumentAudience.Public };
    }

    public Task<DocumentAudience> GetMaxDocumentAudienceAsync(ClaimsPrincipal jwtPrincipal, CancellationToken cancellationToken)
    {
        return Task.FromResult(IsLimited(jwtPrincipal) ? DocumentAudience.Public : DocumentAudience.Project);
    }

    private static bool IsLimited(ClaimsPrincipal token) => token.HasClaim("roles", "Docs.Reader");
}
```

The example injects Beacon's own mapper, so register that one as well:
`builder.Services.AddScoped<ConfiguredMcpCallerMapper>()`.

- **It only narrows.** A REST caller is served the narrowest of your answer, `Users:MaxDocumentAudience` and the matching
  `Systems` entry.
- **It fails closed.** If it throws or answers a value that is not a defined audience, the request is served `Public`
  documents only, and Beacon logs a warning, at most one a minute.
- **No side effects, and quick.** Beacon asks it on every REST request with an accepted bearer token. Do not provision a
  user or change a role or membership in it, and cache what you look up.
- **Answer the same limit in both members.** `/beacon/mcp` reads only `McpCaller.MaxDocumentAudience`, `/beacon/api` only
  this member. A mapper that wraps another one passes the call on.
- **It is optional.** Without it, the answer is `Project`: your mapper sets no limit on `/beacon/api`, only the settings do.

## Upgrading from 4.5: project access

- **User callers need membership on restricted projects.** A user caller reaches a configured project that is restricted only while its Beacon user is a member of it; open configured projects are reached as before. Add the provisioned users as members of the restricted projects they are configured for.
- **User callers without a Beacon user reach only their configured open projects** (before: every configured project).
- **A disabled or archived user's caller reaches nothing from its next call**, also within the minute its mapping is cached.
- **System callers are unchanged**: they reach their configured projects, restricted or not.
- **User callers with a Beacon user need Editor to run SQL tools.** `ask`, `query`, `dry_run` and `feedback` need the user's role in the project to be Editor or above (global role, and membership on a restricted project); the catalog tools need Read only. Users provisioned with the default `DefaultRoleName` `Viewer` now read the catalog but are refused the SQL tools: give them the Editor role (and Editor membership on restricted projects) if they should run SQL.
- **Host endpoint and saved-query tools** follow the same access: host endpoint tools need the caller to reach the host's project, and saved-query tools are listed only where the caller may run saved SQL.
- **New projects are restricted.** A project created after the upgrade by an active Beacon user is restricted, so a user caller configured for it reaches it only once its provisioned Beacon user is a member, with an Editor membership to run SQL tools. Checklist for provisioned users: the default `Viewer` role reads the catalog only; restricted configured projects need membership; the SQL tools need Editor (global role and membership).

## Upgrading from 4.3

The gateway release changes how JWT callers reach MCP. Before upgrading a host that accepts bearer tokens:

- **JWT callers on `/beacon/mcp` now need `Beacon:Mcp:Callers`.** A validated token alone no longer reaches MCP:
  without a matching system or accepted user the caller gets `403`. Configure `Systems` / `Users` for every agent
  platform that calls MCP with a token. API keys are unaffected.
- **Reserved claims are stripped from tokens on every route.** `allowed_projects`, `scope`, `auth_method`,
  `api_key_id` and `caller_*` inside a token are discarded on `/beacon/api/*` too, so a token can no longer carry its
  own project restriction or scope.
- **New mandatory settings once any caller is configured:** `Beacon:Mcp:Callers:AllowedTenants`, bearer
  `Validation.ValidIssuer(s)` and `Validation.ValidAudience(s)` with validation on, and either `RequiredRoles` /
  `RequiredGroups` or `Users:AllowAnyTenantUser = true` for user mode. The host fails at startup with a message that
  names what is missing.
- **App-only tokens need a positive signal**: the `idtyp` optional claim or an app role (see
  [Token classification](#token-classification)).
- **New migrations**, in both providers: `AddMcpAuditCallerIdentity` (audit caller kind/hash),
  `AddHostManagedDataSources`, `AddProjectImportedDocuments`, `AddQueryMcpTools` and `AddHostManagedProjects`
  (`Project.HostManagedKey`). Apply them before the new version starts.

### Hosts whose cookie authentication redirects

A host whose MVC cookie authentication answers an unauthenticated request with a `302` to its login page breaks MCP clients: an MCP
client cannot follow that, and an agent then sees an HTML login page instead of an auth error. Make the cookie
events return status codes for the MCP path:

```csharp
options.Events.OnRedirectToLogin = ctx =>
{
    if (ctx.Request.Path.StartsWithSegments("/beacon/mcp"))
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    ctx.Response.Redirect(ctx.RedirectUri);
    return Task.CompletedTask;
};
options.Events.OnRedirectToAccessDenied = ctx =>
{
    if (ctx.Request.Path.StartsWithSegments("/beacon/mcp"))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    ctx.Response.Redirect(ctx.RedirectUri);
    return Task.CompletedTask;
};
```
