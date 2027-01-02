---
paths:
  - "src/Beacon.Api/{Authentication,Security,Middleware,SignalR,Hubs}/**"
  - "src/Beacon.Core/Authentication/**"
  - "src/Beacon.Core/Authorization/{BeaconActorAccessor,BeaconClaims,BeaconHubUserId}.cs"
  - "src/Beacon.Core/Services/Security/PasswordHasher.cs"
  - "src/Beacon.Core/Configuration/{Authentication,AuthenticationPath,LocalLogin,SessionLifetime,RateLimit,RequestLimits,UserManagement}Options.cs"
  - "src/Beacon.Gateway/**"
  - "src/Beacon.Api/Endpoints/{Login,Auth,Antiforgery,Setup}*.cs"
  - "src/Beacon.SampleProject/Program.cs"
  - "src/Beacon.UI/*.cs"
  - "src/Beacon.Tests/Unit/HostSecurity/**"
---

# Sign-in, sessions and the middleware pipeline

> §1.8 and §1.9 in detail.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.8 Cookie and antiforgery

- §1.8 **Cookie config:** `Beacon.Auth` cookie uses `HttpOnly = true`, `SameSite = Lax`, `SecurePolicy = SameAsRequest`; the opt-in `Beacon:Authentication:Cookie:SecureAlways` (default false) raises it to `Always` (that cookie only; the antiforgery and OIDC cookies keep their own policies) and a startup Warning follows a plain-HTTP listener outside Development while it is off and no forwarded scheme is configured.
- Do not weaken any of these flags (the option only adds a stricter one).
- A single sign-on session's cookie is a browser-session cookie unless the host sets `Beacon:Authentication:Session:PersistSsoCookie` (password sign-in follows "remember me").
- `POST /auth/login` and `POST /auth/logout` require the antiforgery token, anonymous callers included (`AntiforgeryForAnonymousCallers`).

## §1.8 Sessions, sign-out and tokens

- Sessions are revalidated on the server (`BeaconSessionEvents`:
  - user store every `Session:RevalidateMinutes`, security stamp — also carried as the `BeaconClaims.SessionStamp` claim that `BeaconActorAccessor` compares on every request —
  - and the absolute lifetime, which caps the cookie's expiry at sign-in and on every renewal;
  - realtime hub requests are checked every time) —
  - keep every new sign-in path going through the cookie scheme so they apply, and every change that must end a user's sessions renewing the stamp.
- A sign-out everywhere (`UserSessionStore.RenewStampAsync`) also sets `Users.TokensValidAfter`: a bearer token issued before it (`iat` against that instant with no clock-skew allowance; no readable `iat` counts as before) is refused on the REST binding (`BearerRefusal.IssuedBeforeSignOut`) and on `/beacon/mcp` (`McpCaller.TokensValidAfter`, cached by the caller mapper for up to a minute).
- JWKS keys are refreshed every `JwtValidationOptions.JwksRefreshInterval` and kept at most `JwksMaximumStaleness` while the endpoint fails (both bounded at startup).
- The realtime hub addresses a session by `HubUserIdProvider` (`BeaconHubUserId`: the session's `Users.ExternalId`, the actor's `UserId`; none for API keys and MCP callers), registered once by `AddBeaconApiServices`: every `Clients.User` publisher passes that id.

## §1.8 Password sign-in

- Password sign-in is limited per client address and an internal user is locked out after repeated wrong passwords (`Beacon:RateLimits:Login` / `Lockout`, stored on the user);
  - a break-glass account is never locked and waits a growing delay only under `Beacon:RateLimits:BreakGlassThrottle` (off by default: anyone who knows the name could keep it delayed; at most `MaxDelaySeconds` each, in the same lockout columns):
  - a locked or delayed account still runs the password check and gets the generic failure,
  - and every refused attempt runs the same claim and counting statements (none matching for an unknown, uncounted, locked or delayed name; the delay's statement and read-back for every attempt while it is on) and writes no event of its own —
  - a delay is carried on the result (`AuthenticationResult.BreakGlassDelay`) and recorded as the attempt's one event — so timing tells nothing.
- `Beacon:UserManagement:MinimumPasswordLength` only raises the code-configured minimum, and a password change must differ from the current one (checked against the stored hash).
- Password sign-in obeys `Beacon:UserManagement:LocalLogin` (off: the endpoint unmapped, the providers refuse, break-glass names only — exact stored user name, checked by `PasswordSignInGate` after ANY provider) at the endpoint, in `IBeaconAuthenticationService.SignInAsync` AND in the providers; never refuse a name before the password check (timing).
- Passwords are PBKDF2-SHA256 with the iteration count stored in the hash (`v2$<iter>$…`, `PasswordHasher.Iterations`); the unknown-account dummy credential uses the current count, and a weaker stored hash is replaced only after a successful sign-in, by a conditional write on the hash that was verified (never undoing a concurrent password change).
- `RequireMfa` covers the interactive SSO sign-in only — do not describe bearer, MCP, API-key or break-glass access as MFA-protected.

## §1.8 Warp dashboard and Data Protection

- A host that maps the Warp dashboard (Warp 4 and later: `MapWarpDashboard`, routed endpoints) puts an authorization policy on the builder it returns — Warp's default, no convention, admits everyone; the sample maps it only through `MapGuardedWarpDashboard`, which requires Beacon's Admin policy on every dashboard endpoint (pinned by `CookieHostingDefaultsTests`).
- Nothing checks a host that calls `MapWarpDashboard` without one.
- `WarpDashboardGuard.Require` remains for a host still on Warp 3.x, whose dashboard takes an authorization filter in its options.
- Data Protection is the host's: `AddBeaconCookieAuthentication` configures none of it (`AddBeaconDataProtection` is the opt-in default), and outside Development a persisted key ring without `ProtectKeysWith*` fails startup (`DataProtectionKeyEncryptionCheck`).
- Keys stored without encryption are revoked at startup outside Development (`DataProtectionKeyRingStartupCheck`); only `Beacon:DataProtection:AllowUnencryptedKeys` acknowledges an unencrypted ring (a Warning, never silent).

## §1.9 Pipeline order

- §1.9 **Middleware order is load-bearing:** `UseAuthentication` → `BeaconAuthenticationMiddleware` → (`HostUserResolverMiddleware`, only with a host user resolver, §1.13) → `UseAuthorization` → `LoginFormAuthMiddleware`.
- `app.UseBeaconAuthentication()` first adds `BeaconRequestLimitsMiddleware` (body-size and request-time bounds from `Beacon:RequestLimits`, Beacon's routes only, a host's stricter limit wins), then wires the first two,
  - then, only while `Beacon:Embed:Enabled` (never in gateway mode), `EmbedTokenAuthMiddleware` — hosts call it in place of `UseAuthentication`;
  - `app.UseBeaconPipeline()` (the host chain, `Beacon.Gateway`) wires the whole sequence once (problem+json for `/beacon/api` exceptions, MCP challenge, `UseBeaconAuthentication`, `UseAuthorization`, login form, first-run setup, antiforgery) and throws on a second call —
  - preceded by the security headers (`UseBeaconSecurityHeaders`, idempotent, so a host may call it earlier, before `UseStaticFiles`)
  - and followed by the Host/Origin check (`UseBeaconOriginGuard`, after `UseAuthentication` so a remote sign-in callback is answered first;
  - the gateway's `UseBeaconMcpGateway` adds both before the host's `UseAuthentication`, so the check also lets every OpenID Connect scheme's callback, signed-out callback and remote sign-out path through).
- The security headers and the Host/Origin check are bound from `Beacon:Security` (`BeaconHostSecurityOptions`): the CSP only on `/beacon` (`Csp` Enforce|ReportOnly|Off, default Enforce; HSTS stays the host's), the check on state-changing, hub and anonymous Beacon requests against `AllowedOrigins` + `PublicBaseUrl` (else the request's own origin), `OriginGuard` LogOnly (default) | Enforce; a header the response already carries is kept.

## §1.9 `BeaconAuthenticationMiddleware`

- `BeaconAuthenticationMiddleware` is the one ordering point: it picks the scheme of the request's credential as the `Beacon` policy scheme does (`BeaconAuthenticationDefaults.SelectScheme`: `Bearer sk-sem_` → `ApiKeyAuthenticationHandler`, another bearer value → `BeaconJwtAuthenticationHandler` when bearer auth is enabled, else the cookie, only when nothing authenticated the request yet).
- A presented key or bearer token decides whatever the host's schemes read before it (a `Beacon.Auth` cookie as the host's default scheme included), so its scope, projects and `ApiKeyId` apply; it runs after `UseAuthentication` for that reason.
- Without Beacon's schemes registered (no `AddBeaconCookieAuthentication`) it calls the authenticators directly.
- **Host schemes:** `BeaconConfiguration.Authentication.HostSchemes` (code only, empty by default, no Admin setting) names the host's own sign-in schemes; `BeaconSessionAuthenticator` is the one place that picks a session: `Cookies` first, then these in order, the first that succeeds, never merged. They are asked on Beacon's routes only (the scope check stays first), never on a request with a bearer header, accepted or not, and a principal carrying a Beacon API key's, MCP caller's or embed grant's marks is ignored. `HostSchemesStartupCheck` refuses a blank, repeated, unregistered or Beacon-owned name. Only while some are named: the hub (mapped by `MapBeaconApi`) authenticates `Beacon.Session` (`BeaconSessionAuthenticationHandler`) in place of `Cookies`, its connection capped at `RealtimeConnectionLifetime`, and `BeaconAuthorizationResultHandler` answers a refused Beacon API request with Beacon's 401/403 whatever the host's default challenge is. Such a session is the host's: `BeaconSessionEvents` (absolute lifetime, stamp, revalidation) does not apply to it.
- It must populate `context.User` BEFORE `UseAuthorization` evaluates policies, otherwise the first authorization check on a cookie session sees an unauthenticated user.
- It records the result as the request's `IAuthenticateResultFeature` — never assign `context.User` after it, which drops the result SignalR closes hub connections by.
- It calls the API-key and bearer handlers directly, so their principals never pass through a host claims transformation (a transformation must never give a scoped caller a role); the cookie goes through the authentication service.
- A refused API key is a 401 on every Beacon route (also an anonymous one); a refused bearer token is a 401 on an API request (`BeaconApiRequest.Is`, the one heuristic) and otherwise falls through to the cookie.
- Every refusal is one RFC 7807 body (`BeaconAuthenticationResponses`).
- The obsolete `ApiKeyAuthMiddleware`/`BeaconCookieAuthMiddleware` and the gateway's `UseBeaconJwtBearerAuthentication` share the same authenticators.

## §1.9 Which requests Beacon answers for

- Beacon's authentication (security headers, API key, bearer JWT, cookie handlers and middlewares, origin check, login form, first-run setup) scopes itself through `BeaconRequestPaths.IsBeaconRequest`: `/beacon` plus `Beacon:Authentication:AdditionalPaths` (whole-segment, case-insensitive match on `Request.Path`, so the host's `PathBase` is respected; validated at startup, `/` refused; the sample lists `/warp` and `/openapi`).
- Every other request passes untouched, so a Beacon credential never authenticates a host route and a host route is never redirected to Beacon's login or setup page — keep that check first in each of them, and never add a global switch that turns it off.
- The cookie scheme's own events apply the same scope (`BeaconSessionEvents.ValidatePrincipalAsync` rejects the principal and `CheckSlidingExpirationAsync` refuses renewal outside it, before any user-store check and without signing out), so the `Beacon.Auth` cookie authenticates no host route even when `Cookies` is the host's default scheme or named by a host policy; keep that guard first in both events.
- The request limits of `Beacon:RateLimits` (per caller on `/beacon/api` and `/beacon/mcp`, per address on anonymous 401s through `BeaconAuthenticationResponses`, per caller on `ask`; 429 problem+json with `Retry-After`) are applied by Beacon's own endpoint filters and refusal paths, never through the host's `UseRateLimiter`, and count only Beacon's routes.

## §1.9 Pages a signed-out browser reaches

- Which Beacon requests a signed-out browser reaches is endpoint metadata, not a path list:
  - `MapBeaconUi` puts `BeaconUiPage` on the SPA's pages (`BeaconUiPagePolicies`, registered by `AddBeaconApiAuthorization`, checked when the endpoints are built: signed-in callers only while the login form is on, the host's `FallbackPolicy` while it is off;
  - the cookie challenge sends a refused page to the login page, the same target as `LoginFormAuthMiddleware`, no return URL — a host that names another `DefaultChallengeScheme` gets that scheme's challenge instead),
  - `/beacon/login`, `/logout`, `/error` are `.AllowAnonymous()`
  - and `/beacon/setup` takes `BeaconUiSetupPage` (open while user management is on).
- `LoginFormAuthMiddleware` lets through an anonymous endpoint at its exact (Ordinal) mapped path and an endpoint with authorization metadata, and otherwise redirects (fail closed) apart from the login and setup pages, the `/api/` and `/beacon/mcp` surfaces, the `/warp` prefix (Ordinal) and static files — never add a path list back.

## §1.9 Embed routes (§1.19)

- On the three anonymous embed routes (`BeaconEmbedPaths`: whole segments, any case, trailing slash allowed) `IsBeaconRequest` is false, and the embed middleware always replaces `context.User` (the embed principal for a valid `BeaconEmbedGrant`/`BeaconEmbed` credential, never `Bearer`, else anonymous), so no cookie, API key, bearer token or host scheme ever stands there;
  - its limits (`EmbedRateLimiter`) key a grant's budget on the verified grant only, the anonymous page per client address and grant (never per grant alone), and the per-address refusal budget counts refusals only, never refuses a render token the codec verifies, and once spent answers the exchange and page 429 before their lookup;
  - renders are capped per process and per grant (`EmbedRenderLimiter`).
