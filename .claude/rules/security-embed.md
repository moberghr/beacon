---
paths:
  - "src/Beacon.Core/Services/Embed/**"
  - "src/Beacon.Core/Handlers/Embed/**"
  - "src/Beacon.Core/Data/Entities/EmbedGrant.cs"
  - "src/Beacon.Api/**/*Embed*.cs"
  - "src/Beacon.UI/web/src/embed/**"
  - "src/Beacon.UI/web/embed.html"
  - "src/Beacon.Tests/Unit/Embed/**"
---

# Embed surface

> §1.19 in detail. It was the second rule numbered §1.16; every §1.16 cited in code means retention.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.19 Switches and grants

- `Beacon:Embed` (off by default, a deployment lock; none in gateway mode) lets a SecurityAdmin create revocable embed grants that a host backend exchanges for short-lived tokens (5 minutes by default, 15 at most) to frame one approved saved query as a read-only, always PII-masked table through three anonymous routes outside the `/beacon/api` group. User docs: `integrate/embedding` on the docs site.
- `Beacon:Embed:Enabled` is a deployment lock (default off; never on in gateway mode): while off no embed route is mapped and `BeaconEmbedPaths.IsEnabled` keeps the middleware out.
- On, `Beacon:Embed:SigningKey` must pass `EncryptionKeyRequirements` and differ from the encryption key, every previous key and the obsolete `Beacon:EmbedToken` key (`EmbedOptionsValidator`, `ValidateOnStart`, messages never contain a key).
- A SecurityAdmin (or Admin) creates an `EmbedGrant` (one project, one query, one approved runnable version, exact `https` frame origins, an expiry of at most `MaxGrantDays`, every parameter fixed or locked); its `bge_` secret is shown once and only its SHA-256 is stored (§1.3).
- The host backend exchanges the secret (`Authorization: BeaconEmbedGrant`) for an HS256 token (audience `beacon-embed-v2`, at most 900 s, `sub` = the grant's public id) sent as `Authorization: BeaconEmbed`, never `Bearer`; the token is signed, not encrypted, so locked parameter values are readable by the viewer and must never be secrets.
- A grant is revoked, never deleted.

## §1.19 Anonymous routes

- The three anonymous routes (`POST /beacon/api/embed/tokens`, `POST /beacon/api/embed/render`, `GET /beacon/embed/{publicId}`) are outside the `/beacon/api` group, `AllowAnonymous` plus `EmbedEndpointFilter`;
  - `BeaconEmbedPaths` removes them from `BeaconRequestPaths.IsBeaconRequest`, so no cookie, API key or bearer middleware touches them, and `EmbedTokenAuthMiddleware` (last in `UseBeaconAuthentication`) always replaces `context.User` there and records the `IAuthenticateResultFeature`.
- Never add a route to that set, accept a token anywhere else, log a token, secret, origin or parameter value (§1.11), or return a refusal reason: every refusal is `401 {"error":"embed_unavailable"}`.

## §1.19 Rendering

- A render acts as a `BeaconPrincipalKind.Embed` principal for the grant's creator: Viewer ceiling at most, `Read`/`Run` on the grant's project only, never the Admin bypass, live checks on every exchange and render (revoked, expired, superseded, disabled creator, lost membership or unlinked source renders nothing).
- It reaches SQL only through the saved-query executor (`ISqlExecutionGate`, `IRowSecurityResolver`, §1.5, §1.15), with parameters bound as DB parameters, PII always masked (`ForcePiiDetection`, no opt-out) and rows capped by the smaller of the project limit and `Beacon:Embed:MaxRows`.
- The page is served with the strict CSP in `EmbedFrameHeaders` (`frame-ancestors` = the grant's origins, `'none'` for a grant that is not live), `no-referrer`, `no-store` and `nosniff`, and names the same origins in a meta element: its one message to the framing page (the expiry notice, its type only) goes only to one of them, never `*`;
  - the token travels in the URL fragment only;
  - a render needs the page's frame marker and a same-origin request (no CORS).
- Limits are `EmbedRateLimiter` (per grant, per client address; behind a proxy the host runs `UseForwardedHeaders`) and the render slot caps.
- An unframed open of a valid token still renders by design: the short TTL, not a framing check, bounds theft.

## §1.19 Audit

- Every action is audited through `ISecurityAuditRecorder` (`embed.grant_created`, `embed.grant_revoked`, `embed.token_issued`, `embed.token_refused`, `embed.query_rendered`; ids, counts and codes only; refusals and busy renders capped by `EmbedAuditLimiter`).
