namespace Beacon.Core.Mcp;

/// <summary>
/// Why <see cref="ConfiguredMcpCallerMapper"/> mapped a validated token to no caller. The code goes to the log
/// (<see cref="ConfiguredMcpCallerMapper.RefusedEvent"/>) and to the <c>auth.mcp_caller_refused</c> security event; the
/// client is never told it.
/// </summary>
public static class McpCallerRefusalCodes
{
    /// <summary>The token's tenant (<c>tid</c>) is missing or not in <c>Beacon:Mcp:Callers:AllowedTenants</c>.</summary>
    public const string TenantNotAllowed = "tenant_not_allowed";

    /// <summary>The token's issuer is not the authority of <c>Beacon:Mcp:Callers:Oidc</c>.</summary>
    public const string IssuerNotAllowed = "issuer_not_allowed";

    /// <summary>The token's audience is not one of the bearer audiences Beacon validates.</summary>
    public const string AudienceNotAllowed = "audience_not_allowed";

    /// <summary>The token names no subject (<c>oid</c>, <c>azp</c>/<c>appid</c> or <c>sub</c>), or a user token no <c>oid</c>.</summary>
    public const string SubjectMissing = "subject_missing";

    /// <summary>Not a delegated or app-only access token (an ID token, or one that cannot be classified).</summary>
    public const string NotAccessToken = "not_access_token";

    /// <summary>The token lacks one of the scopes in <c>Beacon:Mcp:Callers:Oidc:RequiredScopes</c>.</summary>
    public const string ScopeMissing = "scope_missing";

    /// <summary>The token was issued to a client that is not in <c>Beacon:Mcp:Callers:Oidc:AllowedClientIds</c>.</summary>
    public const string ClientNotAllowed = "client_not_allowed";

    /// <summary>
    /// An app-only token whose client or object id is not in <c>Beacon:Mcp:Callers:Systems</c>, or any client's own token
    /// from the provider in <c>Beacon:Mcp:Callers:Oidc</c>.
    /// </summary>
    public const string SystemNotConfigured = "system_not_configured";

    /// <summary>A user token while <c>Beacon:Mcp:Callers:Users:Enabled</c> is off.</summary>
    public const string UserCallersOff = "user_callers_off";

    /// <summary>The user holds none of the required app roles or groups.</summary>
    public const string RoleOrGroupMissing = "role_or_group_missing";

    /// <summary>The Beacon user for the caller could not be found or created.</summary>
    public const string ProvisioningRefused = "provisioning_refused";

    /// <summary>Access mappings are on and nothing is registered to apply them.</summary>
    public const string AccessReconcilerMissing = "access_reconciler_missing";

    /// <summary>The user's roles and memberships could not be brought up to date.</summary>
    public const string AccessNotUpdated = "access_not_updated";

    /// <summary>The grants stored in Beacon could not be read, so the caller's projects are not known. Try again.</summary>
    public const string GrantsUnavailable = "grants_unavailable";
}
