---
title: OpenID Connect callers on MCP
description: Let people who sign in with an OpenID Connect provider other than Microsoft Entra ID use Beacon's MCP endpoint or the MCP gateway, with OAuth discovery for MCP clients.
---

When your people sign in with an OpenID Connect provider other than Microsoft Entra ID, Beacon can accept that provider's
access tokens on `/beacon/mcp`, and tell MCP clients where to sign in. The option is off until you configure it, and comes
in two forms with the same settings:

| You run | Set it up with | A token's person becomes |
|---|---|---|
| The [MCP gateway](/mcp/gateway/) for your application | `x.Oidc(...)` in place of `x.Entra(...)` | A user of your application, through your `IMcpHostUserResolver` |
| A full Beacon host | `Beacon:Mcp:Callers:Oidc` and `.AddMcpOidcCallers()` | An MCP user caller, with projects from `Beacon:Mcp:Callers:Users` |

For Microsoft Entra ID, use the Entra option ([Entra ID callers](/mcp/entra-callers/)): it also checks the tenant and the
kind of token, so an Entra authority is refused here.

## In the gateway

```csharp
builder.Services.AddBeaconMcpGateway(builder.Configuration, x =>
{
    x.ProjectName = "orders";
    x.Database(db => db.UsePostgreSql(dataSource));
    x.Oidc(o =>
    {
        o.Authority = "https://id.example.com/realms/main";
        o.Audience = "orders-mcp";
        o.RequiredScopes = ["mcp"];
        o.AllowedClientIds = ["mcp-client"];
        o.AccessTokenClaim = "scope";   // only when the provider does not set typ: at+jwt
    });
    x.Users<OrdersMcpUsers>();
});
```

Your resolver gets the issuer as `McpTokenIdentity.TenantId` and the person's subject (`sub`) as
`McpTokenIdentity.ObjectId`. Look the person up by the subject, compared case-sensitively, never by e-mail:

```csharp
public async Task<McpHostUser?> FindAsync(McpTokenIdentity token, CancellationToken cancellationToken)
{
    var user = await db.Users
        .Where(x => x.IsActive)
        .Where(x => x.IdentitySubject == token.ObjectId)
        .SingleOrDefaultAsync(cancellationToken);

    return user == null ? null : new McpHostUser(user.Id.ToString(), user.Name, [new Claim("app_user_id", user.Id.ToString())]);
}
```

A gateway accepts one provider: `Entra(...)` and `Oidc(...)` together fail startup.

## In a full Beacon host

```csharp
builder.Services.AddBeacon(builder.Configuration, options => { /* … */ })
    // …
    .AddMcp()
    .AddApi()
    .AddMcpOidcCallers()
```

```json
{
  "Beacon": {
    "PublicBaseUrl": "https://beacon.example.com",
    "Mcp": {
      "Callers": {
        "Oidc": {
          "Authority": "https://id.example.com/realms/main",
          "Audience": "beacon-mcp",
          "RequiredScopes": [ "mcp" ],
          "AllowedClientIds": [ "mcp-client" ],
          "RolesClaim": "roles"
        },
        "Users": {
          "Enabled": true,
          "RequiredRoles": [ "beacon-user" ],
          "ProjectIds": [ 4 ],
          "GroupProjects": { "finance": [ 7 ] }
        }
      }
    }
  }
}
```

`AddMcpOidcCallers()` (or `services.AddBeaconMcpOidcCallers(configuration)`) does nothing while the section is missing or
`Users:Enabled` is off. The host still needs the bearer middleware that `UseBeaconPipeline()` or
`UseBeaconAuthentication()` adds.

- **`Beacon:Mcp:Callers:Users` works as for Entra**: required roles or groups, projects, scope, highest document audience,
  provisioning, host claims and [access mappings](/mcp/entra-callers/#roles-and-project-membership-from-entra).
  `AllowAnyTenantUser` means any user of the provider.
- **Roles and groups are read only from the claims you name** (`RolesClaim`, `GroupsClaim`), each a top-level claim holding a
  string or a list of strings. Without them no role or group is read, and a rule that needs one fails startup. A role nested
  inside an object (as Keycloak's `realm_access`) needs a mapper at the provider that writes a flat claim. Under
  `ManageMembership: Managed`, a token without the claim counts as holding none, so what its mappings gave is removed.
- **People only.** A client's own token (client credentials) is refused; use an [API key](/security/api-keys/) for a system.
  `Oidc` cannot be combined with `AllowedTenants` or `Systems`.
- **One Beacon user per person.** A provisioned user is stored by subject and issuer, as single sign-on stores its users.
  Someone who also signs in to Beacon with the same provider is one user, so disabling them or signing them out everywhere
  holds for both. The e-mail address is stored only when the token says `email_verified`.
  A user that a [host user resolver](/security/user-management/#keep-users-in-step-from-host-code) created stays separate:
  with the same id or user name, whichever arrives second is refused.
- **MCP only.** These tokens open no session on Beacon's REST API: they get `401` there.
- **One bearer set-up.** A host that already calls `AddBeaconJwtAuthentication`, or sets
  `Beacon:Authentication:Oidc:McpJwksEndpoint`, fails startup until one of them is removed.

## Settings

| Setting | Default | What it does |
|---|---|---|
| `Authority` | Required | The provider's issuer, an `https` URL, spelled exactly as in its tokens (`iss`) and its discovery document, a trailing slash included. |
| `Audience` | Required | The audience (`aud`) the provider puts in tokens for this application. |
| `RequiredScopes` | Required | The scopes a token must carry in `scope` or `scp`, all of them. Also what clients are told to request. |
| `AllowedClientIds` | Required, unless `AllowAnyClient` | The client applications whose tokens are accepted. |
| `AllowAnyClient` | `false` | Accept tokens issued to any client of the provider, for clients that register themselves. Every application registered there can then act for a person who consented to the scope, so list the clients where you can. |
| `AccessTokenClaim` | Unset | A claim only access tokens carry, for a provider that does not set the header `typ: at+jwt`. |
| `JwksEndpoint` | Unset | The signing keys' `https` URL, for a provider without `/.well-known/openid-configuration`. |
| `SubjectClaim` | `sub` | The claim that identifies the person. It must be stable; an e-mail address or a name is refused. |
| `ClientIdClaim` | Unset | The claim that names the client. Unset reads `client_id` and `azp`, which must agree. |
| `RolesClaim`, `GroupsClaim` | Unset | The claims that list roles and groups. Full host only; the gateway refuses them. |

`Beacon:PublicBaseUrl` is required too. The discovery documents advertise it, and without it they would repeat the address
the request named. Startup checks every setting and names the wrong one, never its value.

## Which tokens are accepted

A token must pass all of these:

1. It is signed with an asymmetric key (RSA or ECDSA) that the provider publishes. `alg: none` and shared-secret (HMAC)
   signatures are refused.
2. Its issuer is the `Authority`, its audience contains `Audience`, and it has not expired.
3. It is an access token: `typ: at+jwt`, or the `AccessTokenClaim`. An ID token is refused.
4. It names one person, and is not a client's own token.
5. It carries every required scope, and was issued to an allowed client.
6. Your application knows the person (gateway), or `Users` admits them (full host).

The keys and the discovery document are read together, cached and refreshed as for
[any bearer token](/mcp/entra-callers/#how-a-call-is-resolved): hourly, and kept for at most 24 hours while the provider
cannot be reached, after which calls answer `503`. The discovery document must name exactly the configured `Authority`
and an `https` address for the keys.

In a full host a refusal is logged and audited with its reason (`auth.mcp_caller_refused`):

| Reason | What to check |
|---|---|
| `issuer_not_allowed`, `audience_not_allowed` | The token's `iss` or `aud` is not the configured one. |
| `not_access_token` | An ID token, or no `typ: at+jwt` and no `AccessTokenClaim`. |
| `subject_missing` | No subject, more than one, or one longer than 200 characters. |
| `system_not_configured` | A client's own token. |
| `scope_missing` | A required scope is not in the token. |
| `client_not_allowed` | The client is not in `AllowedClientIds`, or the token names two clients. |
| `role_or_group_missing`, `provisioning_refused`, … | As for [Entra callers](/mcp/entra-callers/#why-a-caller-was-refused). |

A gateway writes the reason to its log. The client is never told why.

## What MCP clients discover

`/.well-known/oauth-protected-resource` lists the `Authority` as the authorization server, and the required scopes plus
`offline_access`. Set `Beacon:Mcp:ProtectedResource` to publish something else, for example when your provider refuses
`offline_access`. The client then signs the person in at the provider directly; Beacon runs no OAuth server.

At the provider:

- [ ] Register the MCP client (or allow dynamic client registration) with the authorization code flow, PKCE and the client's
      redirect URI. Claude's is `https://claude.ai/api/mcp/auth_callback`.
- [ ] Define the scope, and add `Audience` to access tokens that carry it.
- [ ] Check whether access tokens have `typ: at+jwt`. If not, set `AccessTokenClaim` to a claim its ID tokens never carry.
- [ ] Check that access tokens are JWTs. An opaque token cannot be validated and is refused.

A provider that is not an OpenID Connect issuer with published keys, such as an application that signs its own tokens with a
shared secret, cannot be used here.

## Test it

`Moberg.Beacon.Testing` makes tokens of this shape, so a gateway's tests need no provider:

```csharp
var tokens = McpTestTokens.ForOidc("https://id.example.com/realms/main", "orders-mcp");
builder.Services.TrustMcpTestTokens(tokens);

await using var client = await McpTestClient.ConnectAsync(
    http,
    tokens.For("subject-1", scope: "mcp", clientId: "mcp-client"));
```

## Related

- [MCP gateway for your application](/mcp/gateway/)
- [Entra ID callers](/mcp/entra-callers/)
- [Connect AI clients](/mcp/connect/)
- [Settings reference](/security/settings-reference/#mcp-callers)
