---
title: Sign-in & identity
description: "Every way a person or program proves who it is to Beacon: first-run setup, local passwords and break-glass accounts, OIDC/Entra SSO with MFA, bearer JWTs, API keys, sessions and your own sign-in."
---

Beacon recognises five kinds of caller. You can combine them.

| Caller | How it authenticates | Typical use |
|---|---|---|
| Person, password | Beacon's login form against Beacon's user store | Small teams, break-glass |
| Person, SSO | OIDC code flow (Entra ID or any OIDC provider) | Organisations with an identity provider |
| Person, your app | Your host's own authentication scheme | Beacon embedded inside your product |
| Program, API key | `Authorization: Bearer sk-sem_…` | Scripts, CI, MCP clients |
| Program or delegated user, JWT | `Authorization: Bearer <access token>` | Entra-authenticated MCP clients, service-to-service |

## Beacon's user store and first-run setup

`options.EnableUserManagement()` keeps users and roles in Beacon's database. While no administrator exists:

1. Every browser request is redirected to `/beacon/setup`.
2. The setup page asks for a **setup token**: `Beacon:UserManagement:SetupToken` when set (at least 32 characters), otherwise a random token Beacon prints **once to the process console (stderr)** at startup, never to the logger.
3. Whoever presents the token creates the first super admin. `POST /beacon/api/setup/superadmin` is anonymous but throttled per IP; once an administrator exists, setup is closed for good.

:::caution
With several replicas, each one generates its own console token. Set `Beacon:UserManagement:SetupToken` from your secret store for multi-instance deployments, and remove it once setup is done.
:::

Until the first administrator exists, SSO and MCP sign-ins cannot provision other users, and every request except setup, the health check (`/beacon/api/health`) and the MCP discovery documents is redirected to `/beacon/setup`.

### Headless first run (scripts and CI)

The setup token appears on the host's console as `Beacon first-run setup token (enter it on the setup page): <token>`.

```bash
BEACON=https://localhost:7187

curl -s $BEACON/beacon/api/setup/status

curl -s -X POST $BEACON/beacon/api/setup/superadmin \
  -H "Content-Type: application/json" \
  -d '{"setupToken":"<token>","userName":"admin","displayName":"Admin","email":"admin@example.com","password":"<password>","confirmPassword":"<password>"}'

# Sign in with an antiforgery token (login needs one too); keep the cookie jar for later calls.
TOKEN=$(curl -s -c jar.txt $BEACON/beacon/api/csrf | jq -r .token)
curl -s -b jar.txt -c jar.txt -X POST $BEACON/beacon/api/auth/login \
  -H "Content-Type: application/json" -H "X-XSRF-TOKEN: $TOKEN" \
  -d '{"username":"admin","password":"<password>","rememberMe":false}'

curl -s -b jar.txt $BEACON/beacon/api/auth/me
```

State-changing calls with the cookie need an antiforgery token: `GET /beacon/api/csrf` returns `{"token":"…"}` and sets a cookie; send the token as `X-XSRF-TOKEN` **with the same cookie jar**. The token is bound to the signed-in user, so fetch a new one after login:

```bash
TOKEN=$(curl -s -b jar.txt -c jar.txt $BEACON/beacon/api/csrf | jq -r .token)

# A project (you become its ProjectAdmin) …
curl -s -b jar.txt -c jar.txt -X POST $BEACON/beacon/api/projects \
  -H "Content-Type: application/json" -H "X-XSRF-TOKEN: $TOKEN" \
  -d '{"name":"Acme Shop","description":"Shop data"}'
# → {"projectId":1,…}

# … and an Execute-scoped API key for it (the key is returned once).
curl -s -b jar.txt -c jar.txt -X POST $BEACON/beacon/api/api-keys \
  -H "Content-Type: application/json" -H "X-XSRF-TOKEN: $TOKEN" \
  -d '{"name":"ci-mcp","scopes":["Execute"],"allowedProjectIds":[1]}'
# → {"plainTextKey":"sk-sem_…",…}
```

The full request shapes are in the OpenAPI document (`/openapi/v1.json`), once setup is complete.

### Passwords

Passwords are hashed with PBKDF2-SHA256 (600,000 iterations stored in the hash, 32-byte salt; older hashes are upgraded at the next successful sign-in, see [Password hashes](/security/user-management/#password-hashes)). Policy is code-configured: `MinimumPasswordLength` (default 8; `Beacon:UserManagement:MinimumPasswordLength` can raise it, never lower it) and `RequirePasswordComplexity` (default `true`). A password change must set a password different from the current one. A password an administrator sets must be changed at first sign-in. Users change their own password under **Settings**; there is no REST route that sets another user's password.

Password sign-in is throttled to **10 attempts per 60 seconds per client IP** (429 with `Retry-After`), and an internal user is locked out for 15 minutes after 5 wrong passwords (the same generic answer, whatever password is sent; `Beacon:RateLimits:Lockout:Enabled` `false` turns the lockout off). Break-glass accounts are never locked and by default are limited only per client address; `Beacon:RateLimits:BreakGlassThrottle:Enabled` adds a per-account wait (30 seconds after the fifth wrong password, doubling up to 5 minutes), which anyone who knows the name can keep running. IPv6 clients are limited per `/64` block. Behind a proxy the per-IP limit only works if your host runs `UseForwardedHeaders` with the proxy listed. See [Production checklist](/integrate/production/#reverse-proxy) and [Request limits](/getting-started/configuration/#request-limits).

### Turning password sign-in off (break-glass)

With SSO in place, turn local passwords off and keep up to three named break-glass accounts:

```json
{
  "Beacon": {
    "UserManagement": {
      "LocalLogin": {
        "Enabled": false,
        "BreakGlassUserNames": [ "beacon-breakglass" ]
      }
    }
  }
}
```

- `Enabled: false` unmaps `POST /beacon/api/auth/login` (unless break-glass names exist), hides the password form, and makes every password provider refuse.
- `BreakGlassUserNames`: at most three **stored user names**, matched exactly and case-sensitively, enabled and not archived. Each use logs `BreakGlassSignIn` (event 7119, Warning). Treat every occurrence as an incident.
- Startup fails if local login is off and nobody else could sign in (no SSO, no external login, no break-glass name).

## OIDC / SSO

```csharp
builder.Services.AddBeaconOidcAuthentication(builder.Configuration);
```

```json
{
  "Beacon": {
    "Authentication": {
      "Oidc": {
        "Enabled": true,
        "Authority": "https://login.microsoftonline.com/<tenant-id>/v2.0",
        "ClientId": "<app-client-id>",
        "ClientSecret": "<from a secret store>",
        "AllowedTenants": [ "<tenant-id>" ],
        "RequiredGroups": [ "<group-object-id>" ],
        "DefaultRoleName": "Viewer",
        "RequireMfa": true
      }
    }
  }
}
```

| Key | Default | What it does |
|---|---|---|
| `Enabled` | `false` | Master switch. When on, startup validates the section. |
| `Authority`, `ClientId`, `ClientSecret` | Required | Required when enabled. Code flow with PKCE; tokens are not saved in the cookie. Keep the secret in a secret store. |
| `CallbackPath` | `/beacon/signin-oidc` | Redirect URI path to register with the identity provider. Starts with `/` and is not under `/beacon/api` or `/beacon/mcp`. `/signin-oidc` keeps the earlier default. |
| `Scopes` | `openid profile email` | Requested scopes (replaces the list). |
| `AllowedTenants` | None | Entra `tid` values that may sign in. **Required** unless `AllowAnyTenant`. |
| `AllowAnyTenant` | `false` | Skip the tenant check (identity providers without `tid`). Warns at startup with an Entra authority. |
| `BlockGuests` | `true` | Refuse Entra B2B guests (`acct=1`, or `idp` naming another provider). |
| `RequiredGroups` / `RequiredRoles` | None | When either is set, the user needs at least one listed group object id or app role. |
| `DefaultRoleName` | none | Role given to a user created at first SSO sign-in. Unset: new users get **no** role until someone grants one. Cannot be `Admin` or a functional role. |
| `RequireMfa` | `false` | Refuse sign-ins whose ID token has no `amr` containing `mfa` and no `acr` listed in `AcceptedAcrValues`. |
| `AcceptedAcrValues` | None | `acr` values that count as MFA. |
| `EnableFrontChannelLogout` | `false` | Serve `FrontChannelLogoutPath` for identity-provider-initiated logout. |
| `FrontChannelLogoutPath` | `/beacon/signout-oidc` | Front-channel logout URL path to register, served only with `EnableFrontChannelLogout`. Same rules as `CallbackPath`, and different from it. At this path the session is readable, so the provider's `sid` and `iss` must match it. |
| `DisplayName` | `SSO` | Not used. The login page shows a fixed "Continue with single sign-on" button, and the SSO config endpoint returns only `enabled` and `localLoginEnabled`. |

Admission runs **before** any user lookup: tenant → guest block → required group or role. MFA covers the interactive SSO sign-in only. It does not apply to bearer tokens, API keys, MCP callers or break-glass passwords.

Entra app roles can also grant Beacon's [functional permissions](/integrate/access-control/#3-functional-permissions) at sign-in (`Beacon:Authorization:IdpRoles`).

### Beside your own OpenID Connect sign-in

Beacon registers its sign-in as the scheme `Beacon.Oidc` (`BeaconAuthenticationDefaults.OidcScheme`) and answers only
paths under `/beacon`: `CallbackPath`, the signed-out callback `/beacon/signout-callback-oidc` (fixed) and, when on,
`FrontChannelLogoutPath`. Your application can keep the framework's defaults for its own sign-in (`AddOpenIdConnect()`,
scheme `OpenIdConnect`, `/signin-oidc`).

Two OpenID Connect schemes cannot answer one path: only the first registered would receive the requests there. Startup
fails when they do, with a message that names both schemes, the path and the setting to change:

```text
Beacon's single sign-on (Beacon.Oidc) and the authentication scheme 'OpenIdConnect' both answer /signin-oidc, and only one of them would receive the requests there. Set Beacon:Authentication:Oidc:CallbackPath to another path and register it with the identity provider, or change that path on the 'OpenIdConnect' scheme.
```

When you add your own sign-in:

- Sign it in to a cookie of your own. Name your cookie scheme something other than `Cookies`, which is Beacon's session
  cookie scheme, and set your OpenID Connect scheme's `SignInScheme` to it. With Microsoft.Identity.Web, pass that name
  as `cookieScheme` to `AddMicrosoftIdentityWebApp`, whose default is also `Cookies`.
- Name your scheme on your own endpoints and policies (`AuthenticationSchemes` on `[Authorize]` or on the policy).
  Leave `DefaultChallengeScheme` and `DefaultForbidScheme` as `AddBeaconCookieAuthentication` sets them (Beacon's
  cookie): with another default, Beacon's pages challenge that scheme instead of showing Beacon's login page.

## Bearer JWTs

Bearer access tokens work for the REST API and for MCP. They are configured in code:

```csharp
builder.Services.AddBeaconJwtAuthentication(jwt =>
{
    jwt.EnableBearerAuthentication = true;
    jwt.Validation.JwksEndpoint = "https://login.microsoftonline.com/<tenant-id>/discovery/v2.0/keys";
    jwt.Validation.ValidIssuers = [ "https://login.microsoftonline.com/<tenant-id>/v2.0", "https://sts.windows.net/<tenant-id>/" ];
    jwt.Validation.ValidAudiences = [ "api://<beacon-app-id>", "<beacon-app-id>" ];
});
// …
app.UseBeaconAuthentication();   // judges the bearer token, the API key or the cookie, whichever is presented
```

| Option | Default | Notes |
|---|---|---|
| `EnableBearerAuthentication` | `false` | Turns the middleware on. |
| `Validation.JwksEndpoint` or `Validation.SigningKey` | Required | One is required. The JWKS endpoint is an `https` URL (`http` to a loopback host in Development only); a signing key is at least 32 bytes. |
| `Validation.ValidIssuer(s)`, `ValidAudience(s)` | Required | At least one of each; issuer, audience and lifetime validation must stay on. |
| `Validation.ClockSkew` | 5 min | At most 5 minutes. Not applied when a token's `iat` is compared with the user's last sign-out everywhere: a token issued before it is refused. |
| `Validation.JwksRefreshInterval` | 1 hour | How long fetched signing keys are used before they are fetched again; 5 minutes to 24 hours. |
| `Validation.JwksMaximumStaleness` | 24 hours | How long the last good keys are kept while the endpoint cannot be reached; at least the refresh interval, at most 7 days. |
| `AccessTokenClaim` | None | For non-Entra providers: a claim that proves the token is an access token (ID-token claims such as `sub` or `nonce` are refused). |
| `ClaimsMapping` | `sub`, `preferred_username`, `email`, `roles`, `name` | Which claims carry the user id, user name, email, roles and display name. |
| `ExternalLoginEndpoint` | None | Let the login form validate credentials against your own token endpoint (an `https` URL). Internal users still sign in first. |

A token must prove it is an **access** token (Entra: `azp`/`appid` plus `scp` or `roles`; others: `typ: at+jwt` or `AccessTokenClaim`) and must bind to an existing, enabled Beacon user, so bearer tokens on the REST API need Beacon's user management. On `/beacon/mcp`, tokens go through the **MCP caller mapping** instead (`Beacon:Mcp:Callers`). See [Connect AI clients](/mcp/connect/#option-b-entra-id-callers).

## API keys

Users create API keys under **API keys** (`/beacon/api-keys`). A key:

- is `sk-sem_` followed by about 43 random base64 characters, shown **once**, stored as a SHA-256 hash;
- has the **Read** or **Execute** scope (Read: reads only; Execute: everything the owner may do, including running SQL and MCP);
- names **at least one project** the owner can read, and reaches only those;
- expires: 90 days by default, at most `Beacon:ApiKeys:MaxLifetimeDays` (365);
- acts as its owner, capped by the lower of its scope and the owner's current role, never with the Admin bypass and never with a functional permission;
- stops working when its owner is disabled or archived.

Send it as `Authorization: Bearer sk-sem_…`. Details: [API keys](/security/api-keys/).

## Sessions

| Setting | Default | What it does |
|---|---|---|
| `Beacon:Authentication:Session:RevalidateMinutes` | `5` | How often a session is re-checked against the user store (user enabled, not archived, unchanged security stamp; roles reloaded). `0` checks every request. |
| `Beacon:Authentication:Session:AbsoluteLifetimeHours` | `12` | A session ends this long after sign-in, however often it is renewed. "Remember me" cannot extend it. |
| `Beacon:Authentication:Session:PersistSsoCookie` | `false` | A single sign-on session gets a browser-session cookie, dropped when the browser closes. `true` keeps the cookie until it expires (still within `AbsoluteLifetimeHours`). Password sign-in follows "remember me". |

The `Beacon.Auth` cookie is HttpOnly, SameSite=Lax and Secure on HTTPS. Changing a user's roles, password, enabled state or archiving them renews their **security stamp**, which ends every session they have. Users can sign out everywhere themselves; a UserAdmin can do it for them (`POST /beacon/api/users/{id}/sign-out-everywhere`). A sign-out everywhere also refuses the user's bearer tokens issued before it (their `iat`, with no clock-skew allowance; a token without `iat` is refused once the user has been signed out everywhere), on the REST API and on `/beacon/mcp`. The client must then obtain a new token; an identity provider whose clock runs behind Beacon's can have tokens it issues right after the sign-out refused for as long as that lag. Realtime connections close when the session ends, and the UI stops its connection and drops its cached data when it signs out or gets a `401`.

## Your app owns sign-in

When Beacon runs inside your product and your users already sign in to it:

1. Leave `EnableUserManagement()` and `EnableLoginForm` off.
2. Register your authentication scheme as usual, and [name it to Beacon](#name-your-sign-in-scheme); keep `AddBeaconCookieAuthentication("/beacon")` only if you also want the Beacon cookie.
3. Make your principal carry `ClaimTypes.NameIdentifier` and a role claim of `Admin`, `Editor` or `Viewer` (your claims transformation can map your roles).
4. Tell the UI where to send signed-out users, and where your app signs people out:

```csharp
builder.Services.AddBeaconApiServices(x =>
    x.ExternalLogin = new ExternalLoginOptions { LoginUrl = "/account/login", LogoutUrl = "/account/logout" });
```

`LogoutUrl` is optional: a path that starts with a single `/`, or an absolute `http`/`https` URL; anything else fails startup. With it the UI shows **Sign out** and opens that page with a full-page `GET`. Without it the UI shows no **Sign out**.

Without Beacon's user store:

- project membership comes from an `IProjectMembershipSource` you register, or projects stay open;
- only the `Admin` role claim grants functional permissions, unless `Beacon:Authorization:Roles:HonourHostRoleClaims` is `true`, in which case a role claim named like a permission's role grants it.

### Name your sign-in scheme

By default Beacon reads the user your default scheme signed in, or else a session of the scheme named `Cookies`. The
realtime hub reads `Cookies` only. When your browser session belongs to a scheme with another name, name it:

```csharp
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)   // your API's default
    .AddJwtBearer(…)
    .AddCookie("AppSession", …);                                             // your browser session

builder.Services.AddBeaconServices(builder.Configuration, options =>
{
    options.Authentication.HostSchemes = ["AppSession"];
    // …
});
```

On `/beacon` and the prefixes in `Beacon:Authentication:AdditionalPaths`, and nowhere else:

- Your schemes are asked in the order you list them, when no default scheme authenticated the request and it has no
  `Beacon.Auth` session. The first that succeeds is the caller; two sessions are never combined.
- A request with an `Authorization: Bearer` header is never answered with your session, also when the key or token is
  refused. API keys and tokens keep their own scope and projects.
- The realtime hub accepts the same sessions. It closes a connection after
  `Beacon:Authentication:Session:RevalidateMinutes` (at least one minute), and the client reconnects through your scheme.
- An API request that is refused gets Beacon's JSON 401 or 403, even when your default challenge redirects to a sign-in
  page. Register an `IAuthorizationMiddlewareResultHandler` of your own before Beacon's services: one registered later
  replaces Beacon's and decides these answers itself.

Startup fails when an entry is blank, listed twice, not a registered scheme (names are case-sensitive), or one of
Beacon's own, `Cookies` included: Beacon always asks that one first.

:::caution
Name only schemes that sign a person in with a browser session, never a scheme that reads API tokens: its callers would
reach Beacon as people, without a key's scope or an MCP caller mapping.

- Your session keeps its own lifetime and cookie flags. Beacon does not apply its absolute lifetime or "sign out
  everywhere" to it, and Beacon's sign-out does not end it. See
  [Ending your app's session](#ending-your-apps-session).
- With Beacon's user management on, the session acts as the stored user whose external id is its
  `ClaimTypes.NameIdentifier`, an Admin included. Your scheme must issue ids you trust for that. A disabled user is
  still refused.
- If your cookie is `SameSite=None`, set `Beacon:Security:OriginGuard` to `Enforce`, so another site cannot open the
  realtime hub with it.
:::

### Ending your app's session

Your session is yours to end; Beacon cannot do it:

- **Sign out** only opens your `LogoutUrl`. That page clears your session, and the `Beacon.Auth` cookie too if your app issues one. If signing out needs a `POST`, point `LogoutUrl` at a page that asks for it.
- **Sign out everywhere** is not shown to someone signed in with your session, neither for themselves nor for other users in user management: your session carries no Beacon security stamp, so a new stamp ends nothing. To end a person's sessions on every device, do it in your app.
- **Cutting off access** does not need the session to end. With Beacon's user management on, a user you disable in Beacon is refused at their next request, whoever issued the session. Without it, access follows the claims your app puts on the principal.

`POST /beacon/api/users/{id}/sign-out-everywhere` still answers a UserAdmin: it ends the user's `Beacon.Auth` sessions and refuses their bearer tokens issued before it, and leaves your app's sessions as they are.

## Choosing a combination

| Deployment | Recommended |
|---|---|
| Internal tool, small team | User store + login form; one break-glass account. |
| Company with Entra ID | User store + OIDC (`AllowedTenants`, `RequiredGroups`, `RequireMfa`), local login off with one break-glass name, IdP app roles for functional permissions. |
| Embedded in your SaaS | Your sign-in + `ExternalLogin` + a membership source; Beacon cookie optional. |
| AI clients | API keys per person (Execute scope, one project each), or Entra callers for organisation-wide MCP access. |
