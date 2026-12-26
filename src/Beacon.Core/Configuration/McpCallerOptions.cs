using Beacon.Core.Worker.Hosting;
using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Data.Enums;
using Beacon.Core.Mcp;

namespace Beacon.Core.Configuration;

/// <summary>
/// Which JWT callers may use the MCP endpoint, bound from <c>Beacon:Mcp:Callers</c>. Consumed by
/// <see cref="ConfiguredMcpCallerMapper"/>. An absent section accepts no JWT caller on MCP (fail closed):
/// user mode is off by default and there are no systems.
/// <para>
/// When callers are active (<see cref="IsActive"/>) the host refuses to start unless <see cref="AllowedTenants"/> is set
/// and bearer JWT validation checks both issuer and audience (<see cref="McpCallerOptionsValidator"/>).
/// </para>
/// <para>
/// With <see cref="Oidc"/> set, the callers are people of that OpenID Connect provider instead of Entra's: no
/// <see cref="AllowedTenants"/> and no <see cref="Systems"/>, and the keys of the <see cref="Users"/> maps are values of the
/// claims <see cref="McpOidcOptions.RolesClaim"/> and <see cref="McpOidcOptions.GroupsClaim"/> name.
/// </para>
/// </summary>
public sealed class McpCallerOptions
{
    public const string SectionName = "Beacon:Mcp:Callers";

    /// <summary>
    /// Entra tenant ids (<c>tid</c>) whose tokens may be mapped to a caller. Required and non-empty when callers are
    /// active; a token from any other tenant, or without <c>tid</c>, is rejected.
    /// </summary>
    public List<string> AllowedTenants { get; set; } = [];

    /// <summary>
    /// The OpenID Connect provider whose users are the callers, instead of Microsoft Entra ID. Null (default) expects Entra
    /// tokens.
    /// </summary>
    public McpOidcOptions? Oidc { get; set; }

    /// <summary>User mode: a delegated (on-behalf-of) Entra user token, or a person's token of <see cref="Oidc"/>.</summary>
    public McpUserCallerOptions Users { get; set; } = new();

    /// <summary>System mode: an app-only token (matched by <c>ClientId</c>) or a service user (matched by <c>ObjectId</c>).</summary>
    public List<McpSystemCallerOptions> Systems { get; set; } = [];

    /// <summary>True when any JWT caller can be admitted: user mode is on or at least one system is configured.</summary>
    public bool IsActive => Users.Enabled || Systems.Count > 0;
}

public sealed class McpUserCallerOptions
{
    /// <summary>Accept delegated user tokens at all. Default off.</summary>
    public bool Enabled { get; set; }

    /// <summary>App roles (<c>roles</c> claim) that admit a user. Any-of, combined with <see cref="RequiredGroups"/>.</summary>
    public List<string> RequiredRoles { get; set; } = [];

    /// <summary>Group object ids (<c>groups</c> claim) that admit a user. Any-of, combined with <see cref="RequiredRoles"/>.</summary>
    public List<string> RequiredGroups { get; set; } = [];

    /// <summary>
    /// Explicit opt-in to admit every user of the allowed tenants when both <see cref="RequiredRoles"/> and
    /// <see cref="RequiredGroups"/> are empty. Without it, that combination fails startup. Default off.
    /// </summary>
    public bool AllowAnyTenantUser { get; set; }

    /// <summary>Projects granted to every accepted user.</summary>
    public List<int> ProjectIds { get; set; } = [];

    /// <summary>Group id or app role → extra project ids. Additive to <see cref="ProjectIds"/>.</summary>
    public Dictionary<string, List<int>> GroupProjects { get; set; } = [];

    /// <summary>
    /// Host claims a user caller gets per Entra app role value or group object id it holds (the key; matched like
    /// <see cref="GroupProjects"/>). Opt-in: nothing is copied from the token, only the claims listed under a key the
    /// caller holds, added together without duplicates. They reach the host principal an endpoint tool runs as, and
    /// nothing in Beacon reads them. A key cannot contain ':' (the configuration path separator); set such a map in code.
    /// </summary>
    public Dictionary<string, List<McpHostClaimOptions>> HostClaimMappings { get; set; } = [];

    /// <summary>
    /// What an Entra app role value or group object id (the key; matched like <see cref="GroupProjects"/>) gives a
    /// user in Beacon: an optional global role and project roles, Viewer or Editor only. Read only while
    /// <see cref="ManageMembership"/> is not <see cref="McpMembershipManagement.Off"/>. A key cannot contain ':'
    /// (the configuration path separator); set such a map in code.
    /// </summary>
    public Dictionary<string, McpAccessMappingOptions> AccessMappings { get; set; } = [];

    /// <summary>
    /// Whether <see cref="AccessMappings"/> write a user's global role and project member rows: <c>Off</c> (default)
    /// never, <c>Additive</c> adds and raises, <c>Managed</c> also removes and lowers what the token no longer
    /// justifies. Either way only rows the mappings created are ever changed.
    /// </summary>
    public McpMembershipManagement ManageMembership { get; set; } = McpMembershipManagement.Off;

    public McpCallerScope Scope { get; set; } = McpCallerScope.Execute;

    /// <summary>
    /// The highest document audience every Entra user may be served. <c>Project</c> (default) changes nothing;
    /// <c>SignedIn</c> or <c>Public</c> serves them imported documents of that audience only, on MCP and, for the same
    /// person's bearer token, on the REST API.
    /// </summary>
    public DocumentAudience MaxDocumentAudience { get; set; } = DocumentAudience.Project;

    /// <summary>Find or create a Beacon user keyed on the Entra <c>oid</c> so audit rows carry a user id.</summary>
    public bool AutoProvision { get; set; } = true;

    /// <summary>Role given to a user the first time <see cref="AutoProvision"/> creates it.</summary>
    public string DefaultRoleName { get; set; } = "Viewer";
}

/// <summary>How <see cref="McpUserCallerOptions.AccessMappings"/> are applied to stored roles and memberships.</summary>
public enum McpMembershipManagement
{
    Off = 0,
    Additive = 1,
    Managed = 2
}

/// <summary>What one Entra app role or group gives a user (<see cref="McpUserCallerOptions.AccessMappings"/>).</summary>
public sealed class McpAccessMappingOptions
{
    /// <summary>The global role the key gives: <c>Viewer</c> or <c>Editor</c>. Null for none.</summary>
    public string? GlobalRole { get; set; }

    /// <summary>Project id → the role the key gives in that project: <c>Viewer</c> or <c>Editor</c>.</summary>
    public Dictionary<string, string> Projects { get; set; } = [];
}

public sealed class McpSystemCallerOptions
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Matches <c>azp</c>/<c>appid</c> of an app-only (client credentials) token. Mutually exclusive with <see cref="ObjectId"/>.</summary>
    public string? ClientId { get; set; }

    /// <summary>Matches the <c>oid</c> of a service user or service principal. Mutually exclusive with <see cref="ClientId"/>.</summary>
    public string? ObjectId { get; set; }

    public List<int> ProjectIds { get; set; } = [];

    public McpCallerScope Scope { get; set; } = McpCallerScope.Execute;

    /// <summary>
    /// The highest document audience this system may be served. <c>Project</c> (default) changes nothing; <c>SignedIn</c>
    /// or <c>Public</c> serves it imported documents of that audience only.
    /// </summary>
    public DocumentAudience MaxDocumentAudience { get; set; } = DocumentAudience.Project;

    /// <summary>The permission set this identity gets inside the host application (used for in-process API dispatch).</summary>
    public List<McpHostClaimOptions> HostClaims { get; set; } = [];
}

public sealed class McpHostClaimOptions
{
    public string Type { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

/// <summary>Claim types <see cref="McpUserCallerOptions.HostClaimMappings"/> may not grant.</summary>
internal static class McpHostClaimTypes
{
    private const string ObjectIdentifierClaimType = "http://schemas.microsoft.com/identity/claims/objectidentifier";

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        McpCallerClaimTypes.AuthMethod,
        McpCallerClaimTypes.AllowedProjects,
        McpCallerClaimTypes.Scope,
        McpCallerClaimTypes.MaxDocumentAudience,
        McpCallerClaimTypes.ApiKeyId,
        McpCallerClaimTypes.ApiKeyName,
        McpCallerClaimTypes.UserNameClaim,
        ClaimTypes.NameIdentifier,
        "sub",
        "oid",
        ObjectIdentifierClaimType
    };

    public static bool IsReserved(string type)
    {
        var trimmed = type.Trim();

        return Reserved.Contains(trimmed)
            || trimmed.StartsWith("caller_", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("beacon:", StringComparison.OrdinalIgnoreCase);
    }
}

/// <param name="jwtOptions">
/// The bearer JWT options the host registered (<c>AddBeaconJwtAuthentication</c>), or null when bearer JWT is not
/// configured at all.
/// </param>
/// <param name="roleMapping">
/// The functional permission role names (<c>Beacon:Authorization:Roles</c>): a provisioned user's default role may not be
/// one of them, nor the Admin role.
/// </param>
/// <param name="worker">
/// Set in a process registered with <c>AddBeaconWorker</c>: it shares the web host's configuration but accepts no token,
/// so the bearer JWT options are the web host's to check.
/// </param>
internal sealed class McpCallerOptionsValidator(
    JwtAuthenticationOptions? jwtOptions = null,
    IOptions<RoleMappingOptions>? roleMapping = null,
    IConfiguration? configuration = null,
    BeaconWorkerMarker? worker = null) : IValidateOptions<McpCallerOptions>
{
    public ValidateOptionsResult Validate(string? name, McpCallerOptions options)
    {
        var failures = new List<string>();

        if (options.IsActive)
        {
            ValidateActiveCallers(options, failures);
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < options.Systems.Count; i++)
        {
            var system = options.Systems[i];
            var path = $"{McpCallerOptions.SectionName}:Systems:{i}";

            if (string.IsNullOrWhiteSpace(system.Name))
            {
                failures.Add($"{path}:Name is required.");
            }
            else if (!names.Add(system.Name))
            {
                failures.Add($"{path}:Name '{system.Name}' is used by more than one system caller.");
            }

            var hasClientId = !string.IsNullOrWhiteSpace(system.ClientId);
            var hasObjectId = !string.IsNullOrWhiteSpace(system.ObjectId);
            if (hasClientId == hasObjectId)
            {
                failures.Add($"{path} must set exactly one of ClientId or ObjectId.");
            }

            var identity = hasClientId ? $"client:{system.ClientId}" : $"object:{system.ObjectId}";
            if ((hasClientId || hasObjectId) && !identities.Add(identity))
            {
                failures.Add($"{path} matches the same ClientId/ObjectId as another system caller.");
            }

            if (system.ProjectIds.Any(x => x <= 0))
            {
                failures.Add($"{path}:ProjectIds must contain only positive project ids.");
            }

            if (!Enum.IsDefined(system.MaxDocumentAudience))
            {
                failures.Add($"{path}:MaxDocumentAudience must be Project, SignedIn or Public.");
            }

            if (system.HostClaims.Any(x => string.IsNullOrWhiteSpace(x.Type)))
            {
                failures.Add($"{path}:HostClaims entries must set Type.");
            }
        }

        var users = options.Users;
        if (!Enum.IsDefined(users.MaxDocumentAudience))
        {
            failures.Add($"{McpCallerOptions.SectionName}:Users:MaxDocumentAudience must be Project, SignedIn or Public.");
        }

        var userProjectIds = users.ProjectIds.Concat(users.GroupProjects.Values.SelectMany(x => x));
        if (userProjectIds.Any(x => x <= 0))
        {
            failures.Add($"{McpCallerOptions.SectionName}:Users project ids must be positive.");
        }

        if (users.Enabled && users.AutoProvision && string.IsNullOrWhiteSpace(users.DefaultRoleName))
        {
            failures.Add($"{McpCallerOptions.SectionName}:Users:DefaultRoleName is required when AutoProvision is on.");
        }

        if (users.Enabled && users.AutoProvision && (roleMapping?.Value ?? new RoleMappingOptions()).IsPrivilegedRoleName(users.DefaultRoleName))
        {
            failures.Add($"{McpCallerOptions.SectionName}:Users:DefaultRoleName cannot be the Admin role or the role of a functional permission: every provisioned user would administer Beacon.");
        }

        ValidateHostClaimMappings(users, failures);
        ValidateAccessMappings(users, failures);

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }

    // The map decides what a user may do inside the host application: every entry must say what it grants, and none
    // may mint a claim Beacon mints itself or one that says who the caller is. Messages name the key and the claim's
    // position, never a claim value.
    private static void ValidateHostClaimMappings(McpUserCallerOptions users, List<string> failures)
    {
        var section = $"{McpCallerOptions.SectionName}:Users:HostClaimMappings";

        foreach (var (key, claims) in users.HostClaimMappings)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                failures.Add($"{section} has an entry with an empty key: a key is an Entra app role value or a group object id.");
                continue;
            }

            for (var i = 0; i < (claims?.Count ?? 0); i++)
            {
                var type = claims![i]?.Type;
                if (string.IsNullOrWhiteSpace(type))
                {
                    failures.Add($"{section}:{key}:{i}:Type is required. (A key cannot contain ':', the configuration path separator: such an entry is read as nested sections and ends up here.)");
                }
                else if (McpHostClaimTypes.IsReserved(type))
                {
                    failures.Add($"{section}:{key}:{i}:Type '{type}' cannot be mapped: Beacon mints that claim itself, or it identifies the caller.");
                }
            }
        }
    }

    // The map writes roles and memberships: every entry must say what it grants, and none may grant more than Viewer
    // or Editor (never Admin, a functional role or ProjectAdmin). Messages name the key, never more.
    private static void ValidateAccessMappings(McpUserCallerOptions users, List<string> failures)
    {
        var section = $"{McpCallerOptions.SectionName}:Users:AccessMappings";

        if (users.ManageMembership != McpMembershipManagement.Off && users.Enabled && !users.AutoProvision)
        {
            failures.Add($"{McpCallerOptions.SectionName}:Users:ManageMembership needs AutoProvision: roles and memberships are stored on the provisioned Beacon user.");
        }

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, mapping) in users.AccessMappings)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                failures.Add($"{section} has an entry with an empty key: a key is an Entra app role value or a group object id.");
                continue;
            }

            if (!keys.Add(key))
            {
                failures.Add($"{section}:{key} is listed more than once in keys that differ only in case.");
            }

            var hasGlobalRole = !string.IsNullOrWhiteSpace(mapping?.GlobalRole);
            if (hasGlobalRole && ExternalAccessMappings.GlobalRoleOf(mapping!.GlobalRole) == null)
            {
                failures.Add($"{section}:{key}:GlobalRole must be Viewer or Editor: the Admin role and the functional roles are never granted through a mapping.");
            }

            var projects = mapping?.Projects ?? [];
            if (!hasGlobalRole && projects.Count == 0)
            {
                failures.Add($"{section}:{key} grants nothing: set GlobalRole or Projects. (A key cannot contain ':', the configuration path separator: such an entry is read as nested sections and ends up here.)");
            }

            foreach (var (projectId, role) in projects)
            {
                if (ExternalAccessMappings.ProjectIdOf(projectId) == null)
                {
                    failures.Add($"{section}:{key}:Projects has a key that is not a positive project id.");
                }

                if (ExternalAccessMappings.ProjectRoleOf(role) == null)
                {
                    failures.Add($"{section}:{key}:Projects roles must be Viewer or Editor: ProjectAdmin is assigned by hand.");
                }
            }
        }
    }

    // Callers can be admitted: a token's signature alone must never be enough. Issuer and audience validation have to
    // be on with explicit values (Entra's JWKS signs tokens for every tenant and every resource), the tenant list has
    // to be explicit, and user mode must not silently admit a whole tenant.
    private void ValidateActiveCallers(McpCallerOptions options, List<string> failures)
    {
        var section = McpCallerOptions.SectionName;

        if (options.Oidc != null)
        {
            ValidateOidc(options, options.Oidc, failures);
        }
        else if (options.AllowedTenants.Count == 0 || options.AllowedTenants.Any(string.IsNullOrWhiteSpace))
        {
            failures.Add($"{section}:AllowedTenants must list the Entra tenant id(s) whose tokens are accepted when MCP callers are configured.");
        }

        var users = options.Users;
        if (users.Enabled && users.RequiredRoles.Count == 0 && users.RequiredGroups.Count == 0 && !users.AllowAnyTenantUser)
        {
            failures.Add($"{section}:Users has no RequiredRoles or RequiredGroups, which admits every user of the tenant. Set RequiredRoles/RequiredGroups, or set Users:AllowAnyTenantUser = true to allow that explicitly.");
        }

        if (worker != null)
        {
            return;
        }

        if (jwtOptions == null || !jwtOptions.EnableBearerAuthentication)
        {
            failures.Add($"{section} is configured but bearer JWT authentication is not enabled (AddBeaconJwtAuthentication with EnableBearerAuthentication = true, or AddMcpOidcCallers for {McpOidcOptions.SectionName}).");
            return;
        }

        var validation = jwtOptions.Validation;
        if (!validation.ValidateIssuer || validation.EffectiveIssuers().Count == 0)
        {
            failures.Add($"{section} requires bearer JWT issuer validation: set Validation.ValidIssuer (or ValidIssuers) and keep ValidateIssuer on.");
        }

        if (!validation.ValidateAudience || validation.EffectiveAudiences().Count == 0)
        {
            failures.Add($"{section} requires bearer JWT audience validation: set Validation.ValidAudience (or ValidAudiences) to Beacon's app registration and keep ValidateAudience on.");
        }
    }

    // The other provider takes Entra's place: the two never mix, and the tokens must be validated with exactly what the
    // section names.
    private void ValidateOidc(McpCallerOptions options, McpOidcOptions oidc, List<string> failures)
    {
        const string section = McpOidcOptions.SectionName;
        const string usersSection = $"{McpCallerOptions.SectionName}:Users";
        failures.AddRange(oidc.Failures(section));

        if (options.AllowedTenants.Count > 0 || options.Systems.Count > 0)
        {
            failures.Add($"{section} cannot be combined with AllowedTenants or Systems, which are Entra's: use one identity provider, and API keys for systems.");
        }

        if (worker == null && configuration != null && McpOidcOptions.PublicBaseUrlFailure(configuration) is { } publicBaseUrl)
        {
            failures.Add(publicBaseUrl);
        }

        var users = options.Users;
        if (users.RequiredRoles.Count > 0 && oidc.RolesClaim == null)
        {
            failures.Add($"{usersSection}:RequiredRoles needs {section}:RolesClaim: no role is read from a token without it.");
        }

        if (users.RequiredGroups.Count > 0 && oidc.GroupsClaim == null)
        {
            failures.Add($"{usersSection}:RequiredGroups needs {section}:GroupsClaim: no group is read from a token without it.");
        }

        var usesKeys = users.GroupProjects.Count > 0
            || users.HostClaimMappings.Count > 0
            || users.AccessMappings.Count > 0
            || users.ManageMembership != McpMembershipManagement.Off;
        if (usesKeys && oidc.RolesClaim == null && oidc.GroupsClaim == null)
        {
            failures.Add($"{usersSection} maps roles or groups, but neither {section}:RolesClaim nor {section}:GroupsClaim is set: no role or group is read from a token without them.");
        }

        if (worker != null || jwtOptions == null)
        {
            return;
        }

        var validation = jwtOptions.Validation;
        if (!string.IsNullOrEmpty(validation.SigningKey)
            || !validation.EffectiveIssuers().SequenceEqual([oidc.Authority], StringComparer.Ordinal)
            || !validation.EffectiveAudiences().SequenceEqual([oidc.Audience], StringComparer.Ordinal))
        {
            failures.Add($"{section} does not match the bearer JWT validation in force, which must use the provider's published keys (no SigningKey) and accept exactly its Authority as issuer and its Audience. Call AddMcpOidcCallers() and set up no other bearer JWT authentication (Beacon:Authentication:Oidc:McpJwksEndpoint included).");
        }
    }
}
