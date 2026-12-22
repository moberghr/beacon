using Beacon.Core.Configuration;
using Beacon.Core.Mcp;
using Microsoft.Extensions.Configuration;

namespace Beacon.Core.Authentication;

/// <summary>
/// Single sign-on (OIDC), bound from <c>Beacon:Authentication:Oidc</c>. Every reader of the section goes through
/// <see cref="FromConfiguration"/> or <c>IOptions&lt;OidcAuthenticationOptions&gt;</c>, never through the raw keys.
/// </summary>
public class OidcAuthenticationOptions
{
    public const string SectionName = "Beacon:Authentication:Oidc";

    /// <summary>The default <see cref="CallbackPath"/>, under Beacon's own path so it never takes the framework's <c>/signin-oidc</c>.</summary>
    public const string DefaultCallbackPath = "/beacon/signin-oidc";

    /// <summary>The default <see cref="FrontChannelLogoutPath"/>.</summary>
    public const string DefaultFrontChannelLogoutPath = "/beacon/signout-oidc";

    /// <summary>
    /// Where the handler answers the identity provider's return after a sign-out it started. Beacon never starts one (its
    /// logout clears only its own cookie), so nothing is registered for this path; it is fixed under Beacon's own path so it
    /// never takes the framework's <c>/signout-callback-oidc</c> from a host's own sign-in.
    /// </summary>
    public const string SignedOutCallbackPath = "/beacon/signout-callback-oidc";

    public bool Enabled { get; set; } = false;
    public string? Authority { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>
    /// Where the identity provider returns the browser after sign-in: register <c>&lt;origin&gt;</c> plus this path as the redirect URI.
    /// Defaults to <see cref="DefaultCallbackPath"/>; <c>/signin-oidc</c> keeps the earlier default.
    /// </summary>
    public string CallbackPath { get; set; } = DefaultCallbackPath;

    public IList<string> Scopes { get; set; } = new List<string> { "openid", "profile", "email" };

    /// <summary>
    /// Role given to a user Beacon provisions on their first SSO sign-in. Unset (the default) provisions the user with
    /// no role: they can sign in but see nothing until an administrator assigns a role.
    /// </summary>
    public string? DefaultRoleName { get; set; }

    public string DisplayName { get; set; } = "SSO";
    public string? McpJwksEndpoint { get; set; }

    /// <summary>
    /// Entra tenant ids (<c>tid</c> claim) whose users may sign in. Required unless <see cref="AllowAnyTenant"/> is set.
    /// </summary>
    public IList<string> AllowedTenants { get; set; } = new List<string>();

    /// <summary>
    /// Explicit opt-in to skip the tenant check, for identity providers that issue no <c>tid</c> claim (the
    /// <see cref="Authority"/> then decides who can sign in). Default off.
    /// </summary>
    public bool AllowAnyTenant { get; set; }

    /// <summary>
    /// Rejects Entra B2B guests: an <c>acct</c> claim of <c>1</c>, or an <c>idp</c> claim naming another identity
    /// provider than the signing tenant. Default on.
    /// </summary>
    public bool BlockGuests { get; set; } = true;

    /// <summary>
    /// Group object ids (<c>groups</c> claim). When this or <see cref="RequiredRoles"/> is set, a user must hold at
    /// least one listed group or role.
    /// </summary>
    public IList<string> RequiredGroups { get; set; } = new List<string>();

    /// <summary>
    /// App roles (<c>roles</c> claim). When this or <see cref="RequiredGroups"/> is set, a user must hold at least one
    /// listed role or group.
    /// </summary>
    public IList<string> RequiredRoles { get; set; } = new List<string>();

    /// <summary>
    /// Serves the OIDC front-channel sign-out at <see cref="FrontChannelLogoutPath"/>. Default off: an anonymous GET there
    /// would otherwise end the user's Beacon session.
    /// </summary>
    public bool EnableFrontChannelLogout { get; set; }

    /// <summary>
    /// The front-channel sign-out path, served only while <see cref="EnableFrontChannelLogout"/> is on: register
    /// <c>&lt;origin&gt;</c> plus this path as the front-channel logout URL. Defaults to <see cref="DefaultFrontChannelLogoutPath"/>,
    /// where the session is readable, so the request's <c>sid</c> and <c>iss</c> must match it; <c>/signout-oidc</c> keeps the
    /// earlier default.
    /// </summary>
    public string FrontChannelLogoutPath { get; set; } = DefaultFrontChannelLogoutPath;

    /// <summary>
    /// Requires multi-factor authentication at SSO sign-in: the ID token's <c>amr</c> claim must contain <c>mfa</c>, or its
    /// <c>acr</c> claim must be one of <see cref="AcceptedAcrValues"/>. A sign-in with neither is refused like a subject
    /// that is not admitted. Default off. Check what your identity provider puts in the ID token before turning it on.
    /// </summary>
    public bool RequireMfa { get; set; }

    /// <summary>
    /// <c>acr</c> values (exact) that count as multi-factor authentication when <see cref="RequireMfa"/> is on. Empty by
    /// default: only <c>amr</c> containing <c>mfa</c> counts.
    /// </summary>
    public IList<string> AcceptedAcrValues { get; set; } = new List<string>();

    /// <summary>
    /// Binds <see cref="SectionName"/> from <paramref name="configuration"/>; an absent section gives the defaults (SSO off).
    /// </summary>
    public static OidcAuthenticationOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return configuration.GetSection(SectionName).Get<OidcAuthenticationOptions>() ?? new OidcAuthenticationOptions();
    }

    /// <summary>The <see cref="Authority"/> without a trailing slash while SSO is <see cref="Enabled"/>, else null.</summary>
    public string? GetEnabledAuthority()
    {
        return Enabled ? Authority?.TrimEnd('/') : null;
    }

    /// <summary>
    /// Fails startup when SSO is enabled without its required settings, without a tenant admission rule, or with a path
    /// setting the handler cannot serve.
    /// </summary>
    public void Validate()
    {
        if (!Enabled)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(Authority)
            || string.IsNullOrWhiteSpace(ClientId)
            || string.IsNullOrWhiteSpace(ClientSecret))
        {
            throw new InvalidOperationException(
                $"{SectionName} is Enabled but Authority, ClientId, or ClientSecret is missing.");
        }

        if (!AllowAnyTenant && !AllowedTenants.Any(x => !string.IsNullOrWhiteSpace(x)))
        {
            throw new InvalidOperationException(
                $"{SectionName} is Enabled but admits every tenant: set AllowedTenants to your tenant id(s), " +
                "or set AllowAnyTenant to true when your identity provider issues no tenant (tid) claim.");
        }

        ValidatePath(nameof(CallbackPath), CallbackPath);
        if (SamePath(CallbackPath, SignedOutCallbackPath))
        {
            throw new InvalidOperationException(
                $"{SectionName}:{nameof(CallbackPath)} must differ from Beacon's signed-out callback path {SignedOutCallbackPath}.");
        }

        if (!EnableFrontChannelLogout)
        {
            return;
        }

        ValidatePath(nameof(FrontChannelLogoutPath), FrontChannelLogoutPath);
        if (SamePath(FrontChannelLogoutPath, SignedOutCallbackPath) || SamePath(FrontChannelLogoutPath, CallbackPath))
        {
            throw new InvalidOperationException(
                $"{SectionName}:{nameof(FrontChannelLogoutPath)} must differ from {nameof(CallbackPath)} and from Beacon's signed-out callback path {SignedOutCallbackPath}.");
        }
    }

    // The handler matches a request to its paths as PathString does: ignoring case, otherwise exactly.
    private static bool SamePath(string first, string second)
    {
        return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidatePath(string key, string? path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/' || path.Length == 1)
        {
            throw new InvalidOperationException($"{SectionName}:{key} must be a path that starts with '/', such as /beacon/signin-oidc.");
        }

        // Beacon's API and MCP routes apply their request limits before authentication runs, and answer as an API.
        var apiPath = $"{AuthenticationPathOptions.BeaconPath}/api";
        if (IsUnder(path, apiPath) || IsUnder(path, McpDiscoveryPaths.McpPath))
        {
            throw new InvalidOperationException($"{SectionName}:{key} cannot be under {apiPath} or {McpDiscoveryPaths.McpPath}.");
        }
    }

    // Whole segments, as PathString.StartsWithSegments: /beacon/api and /beacon/api/x are under /beacon/api, /beacon/apis is not.
    private static bool IsUnder(string path, string prefix)
    {
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && (path.Length == prefix.Length || path[prefix.Length] == '/');
    }
}
