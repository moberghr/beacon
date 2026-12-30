using Microsoft.Extensions.Configuration;
using Beacon.Core.Authentication;

namespace Beacon.Core.Configuration;

/// <summary>
/// An OpenID Connect provider other than Microsoft Entra ID whose access tokens may call <c>/beacon/mcp</c>: the MCP
/// gateway's <c>Oidc(...)</c>, or <see cref="SectionName"/> for a full Beacon host (<c>AddMcpOidcCallers</c>). Absent by
/// default. A token is accepted only when it is signed by the authority's keys, names exactly this issuer and audience,
/// is provably an access token of a person, carries every one of <see cref="RequiredScopes"/> and was issued to one of
/// <see cref="AllowedClientIds"/>.
/// </summary>
public sealed class McpOidcOptions
{
    public const string SectionName = $"{McpCallerOptions.SectionName}:Oidc";

    // Users.IdentityProvider holds the issuer.
    private const int MaxAuthorityLength = 500;

    // Claims a person can often edit at the provider, and claims with a meaning of their own in the protocol: none of them
    // is a stable id, and none is a list of roles or groups.
    private static readonly HashSet<string> UnsuitableClaims = new(StringComparer.OrdinalIgnoreCase)
    {
        "iss", "aud", "exp", "iat", "nbf", "jti", "azp", "client_id", "cid", "scope", "scp", "typ", "nonce", "acr", "amr", "auth_time",
        "email", "email_verified", "name", "preferred_username", "upn", "unique_name", "nickname", "given_name", "middle_name",
        "family_name", "profile", "picture", "website", "phone_number", "address", "locale", "zoneinfo"
    };

    /// <summary>
    /// The provider's issuer identifier, an https URL, exactly as its tokens (<c>iss</c>) and its discovery document
    /// (<c>issuer</c>) spell it, a trailing slash included. The signing keys come from the <c>jwks_uri</c> of
    /// <c>{Authority}/.well-known/openid-configuration</c>, and the MCP discovery document sends clients here. Required.
    /// </summary>
    public string Authority { get; set; } = string.Empty;

    /// <summary>
    /// The signing keys' https URL, for a provider without an OpenID Connect discovery document. Empty reads it from the
    /// discovery document.
    /// </summary>
    public string? JwksEndpoint { get; set; }

    /// <summary>The audience (<c>aud</c>) the provider puts in tokens for this application. Required.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>
    /// The scopes a token must carry in <c>scope</c> or <c>scp</c>, all of them, compared exactly. Also what the MCP
    /// discovery document tells clients to request. At least one is required.
    /// </summary>
    public List<string> RequiredScopes { get; set; } = [];

    /// <summary>The client applications whose tokens are accepted, compared exactly. Required unless <see cref="AllowAnyClient"/>.</summary>
    public List<string> AllowedClientIds { get; set; } = [];

    /// <summary>
    /// Explicit opt-in to accept a token issued to any client of the provider, for clients that register themselves
    /// (dynamic client registration) and so have no id to list. Default off.
    /// </summary>
    public bool AllowAnyClient { get; set; }

    /// <summary>
    /// The claim that marks an access token when the provider does not set the RFC 9068 header <c>typ: at+jwt</c>
    /// (<see cref="JwtAuthenticationOptions.AccessTokenClaim"/>), for example <c>scope</c>: one it never puts in ID tokens.
    /// Default null: only <c>at+jwt</c> tokens.
    /// </summary>
    public string? AccessTokenClaim { get; set; }

    /// <summary>
    /// The claim that identifies the person: stable, never reassigned and not editable by the person. Default <c>sub</c>. An
    /// e-mail address or a name is refused at startup.
    /// </summary>
    public string SubjectClaim { get; set; } = "sub";

    /// <summary>The claim that names the client application. Default null: <c>client_id</c> or <c>azp</c>, which must agree.</summary>
    public string? ClientIdClaim { get; set; }

    /// <summary>
    /// The top-level claim that lists the person's roles, for the role keys of <c>Beacon:Mcp:Callers:Users</c>. Default null:
    /// no role is read. Refused by the MCP gateway, which reads none.
    /// </summary>
    public string? RolesClaim { get; set; }

    /// <summary>
    /// The top-level claim that lists the person's groups, for the group keys of <c>Beacon:Mcp:Callers:Users</c>. Default
    /// null: no group is read. Refused by the MCP gateway, which reads none.
    /// </summary>
    public string? GroupsClaim { get; set; }

    /// <summary>Everything wrong with the options, naming each under <paramref name="path"/>; never a configured value.</summary>
    internal IReadOnlyList<string> Failures(string path)
    {
        var failures = new List<string>();
        ValidateAuthority(path, failures);

        if (!string.IsNullOrWhiteSpace(JwksEndpoint) && !IsPlainHttps(JwksEndpoint))
        {
            failures.Add($"{path}:{nameof(JwksEndpoint)} must be an absolute https URL.");
        }

        if (string.IsNullOrWhiteSpace(Audience) || Audience != Audience.Trim())
        {
            failures.Add($"{path}:{nameof(Audience)} is required, without surrounding spaces: the audience the provider puts in tokens for this application.");
        }

        if (RequiredScopes.Count == 0 || RequiredScopes.Any(x => string.IsNullOrWhiteSpace(x) || x.Any(char.IsWhiteSpace)))
        {
            failures.Add($"{path}:{nameof(RequiredScopes)} must list at least one scope, each without spaces.");
        }

        if (AllowedClientIds.Any(string.IsNullOrWhiteSpace))
        {
            failures.Add($"{path}:{nameof(AllowedClientIds)} has an empty entry.");
        }

        if (AllowedClientIds.Count == 0 && !AllowAnyClient)
        {
            failures.Add($"{path}:{nameof(AllowedClientIds)} is empty, which would accept tokens issued to every client of the provider: list the MCP clients, or set {nameof(AllowAnyClient)} = true to allow that explicitly.");
        }

        if (AllowedClientIds.Count > 0 && AllowAnyClient)
        {
            failures.Add($"{path} sets both {nameof(AllowedClientIds)} and {nameof(AllowAnyClient)}: choose one.");
        }

        ValidateClaims(path, failures);

        return failures;
    }

    /// <summary>
    /// Why <c>Beacon:PublicBaseUrl</c> cannot serve these callers, or null: without it the discovery documents would be
    /// built from the request's Host header, which the caller controls.
    /// </summary>
    internal static string? PublicBaseUrlFailure(IConfiguration configuration)
    {
        const string key = "Beacon:PublicBaseUrl";

        return Uri.TryCreate(configuration[key]?.Trim(), UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))
            ? null
            : $"{key} must be the absolute https URL clients use (http for a loopback host only) while an OpenID Connect provider is configured for MCP: the discovery documents advertise it.";
    }

    /// <summary>
    /// The bearer validation these options stand for: the authority's keys (asymmetric algorithms only), this issuer, this
    /// audience, and no use outside <c>/beacon/mcp</c>.
    /// </summary>
    internal void ApplyTo(JwtAuthenticationOptions jwt)
    {
        jwt.EnableBearerAuthentication = true;
        jwt.RestrictToMcp = true;
        jwt.AccessTokenClaim = AccessTokenClaim;
        jwt.ClaimsMapping.UserIdClaim = SubjectClaim;
        jwt.Validation.Authority = Authority;
        jwt.Validation.JwksEndpoint = string.IsNullOrWhiteSpace(JwksEndpoint) ? null : JwksEndpoint.Trim();
        jwt.Validation.ValidIssuers = [Authority];
        jwt.Validation.ValidAudiences = [Audience];
        jwt.Validation.ValidateIssuer = true;
        jwt.Validation.ValidateAudience = true;
    }

    /// <summary>What an MCP client is told about signing in, for each setting the host leaves unset.</summary>
    internal void ApplyTo(McpProtectedResourceOptions resource)
    {
        if (resource.AuthorizationServers.Count == 0)
        {
            resource.AuthorizationServers = [Authority];
        }

        if (resource.ScopesSupported.Count == 0)
        {
            resource.ScopesSupported = RequiredScopes
                .Append(McpProtectedResourceOptions.OfflineAccessScope)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
    }

    private void ValidateAuthority(string path, List<string> failures)
    {
        // Compared exactly with the token's issuer and published as written, so nothing is trimmed or completed.
        if (!IsPlainHttps(Authority)
            || Authority.Any(char.IsWhiteSpace)
            || Authority.Contains('{')
            || Authority.Length > MaxAuthorityLength)
        {
            failures.Add($"{path}:{nameof(Authority)} must be the provider's issuer: an absolute https URL without user name, query or fragment, exactly as its tokens name it.");
            return;
        }

        if (BearerUserBinding.IsEntraIssuer(Authority))
        {
            failures.Add($"{path}:{nameof(Authority)} is Microsoft Entra ID: use the Entra option (Entra(...) in the gateway, AllowedTenants for MCP callers), which checks the tenant and the kind of token.");
        }
    }

    // Claims are read by their exact names.
    private void ValidateClaims(string path, List<string> failures)
    {
        var names = new[]
        {
            (Name: nameof(AccessTokenClaim), Claim: AccessTokenClaim),
            (Name: nameof(SubjectClaim), Claim: SubjectClaim),
            (Name: nameof(ClientIdClaim), Claim: ClientIdClaim),
            (Name: nameof(RolesClaim), Claim: RolesClaim),
            (Name: nameof(GroupsClaim), Claim: GroupsClaim)
        };
        foreach (var (name, _) in names.Where(x => x.Claim != null && (x.Claim.Length == 0 || x.Claim.Any(char.IsWhiteSpace))))
        {
            failures.Add($"{path}:{name} must be a claim name without spaces; leave it out for the default.");
        }

        if (AccessTokenClaim != null && JwtAuthenticationOptions.IsIdTokenClaim(AccessTokenClaim))
        {
            failures.Add($"{path}:{nameof(AccessTokenClaim)} names a claim an ID token can carry: name one the provider puts in access tokens only.");
        }

        if (SubjectClaim == null || UnsuitableClaims.Contains(SubjectClaim))
        {
            failures.Add($"{path}:{nameof(SubjectClaim)} must name a stable id of the person (sub, for one), never an e-mail address, a name or a protocol claim.");
        }

        foreach (var (name, claim) in names.Where(x => x.Name is nameof(RolesClaim) or nameof(GroupsClaim)))
        {
            if (claim != null && (UnsuitableClaims.Contains(claim) || string.Equals(claim, "sub", StringComparison.OrdinalIgnoreCase)))
            {
                failures.Add($"{path}:{name} must name a claim that lists the person's roles or groups, never one that identifies the person or belongs to the protocol.");
            }
        }
    }

    private static bool IsPlainHttps(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.UserInfo.Length == 0
            && uri.Query.Length == 0
            && uri.Fragment.Length == 0;
    }
}
