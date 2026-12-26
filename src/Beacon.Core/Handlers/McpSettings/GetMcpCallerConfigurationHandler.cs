using Warp.Core.Handlers;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Mcp;

namespace Beacon.Core.Handlers.McpSettings;

internal sealed class GetMcpCallerConfigurationHandler(
    IOptions<McpCallerOptions> callerOptions,
    IMcpCallerMapper callerMapper,
    JwtAuthenticationOptions? jwtOptions = null)
    : IRequestHandler<GetMcpCallerConfigurationQuery, GetMcpCallerConfigurationResult>
{
    public Task<GetMcpCallerConfigurationResult> HandleAsync(GetMcpCallerConfigurationQuery request, CancellationToken cancellationToken)
    {
        var callers = callerOptions.Value;
        var users = callers.Users;
        var bearerEnabled = jwtOptions?.EnableBearerAuthentication == true;

        var result = new GetMcpCallerConfigurationResult
        {
            InEffect = callerMapper is ConfiguredMcpCallerMapper,
            BearerEnabled = bearerEnabled,
            Issuers = bearerEnabled ? Sorted(jwtOptions!.Validation.EffectiveIssuers()) : [],
            Audiences = bearerEnabled ? Sorted(jwtOptions!.Validation.EffectiveAudiences()) : [],
            AllowedTenants = Sorted(callers.AllowedTenants),
            Oidc = callers.Oidc is not { } oidc
                ? null
                : new McpOidcCallerConfiguration
                {
                    Authority = oidc.Authority,
                    RequiredScopes = Sorted(oidc.RequiredScopes),
                    AllowedClientIds = Sorted(oidc.AllowedClientIds),
                    AllowAnyClient = oidc.AllowAnyClient,
                    SubjectClaim = oidc.SubjectClaim,
                    RolesClaim = oidc.RolesClaim,
                    GroupsClaim = oidc.GroupsClaim
                },
            Users = new McpUserCallerConfiguration
            {
                Enabled = users.Enabled,
                RequiredRoles = Sorted(users.RequiredRoles),
                RequiredGroups = Sorted(users.RequiredGroups),
                AllowAnyTenantUser = users.AllowAnyTenantUser,
                ProjectIds = Sorted(users.ProjectIds),
                GroupProjects = users.GroupProjects
                    .OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => new McpGroupProjectsConfiguration(x.Key, Sorted(x.Value ?? [])))
                    .ToArray(),
                AccessMappings = users.AccessMappings
                    .Where(x => x.Value != null)
                    .OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => new McpAccessMappingConfiguration(
                        x.Key,
                        x.Value.GlobalRole,
                        x.Value.Projects
                            .OrderBy(y => y.Key, StringComparer.Ordinal)
                            .Select(y => new McpAccessMappingProject(y.Key, y.Value))
                            .ToArray()))
                    .ToArray(),
                ManageMembership = users.ManageMembership.ToString(),
                Scope = users.Scope.ToString(),
                AutoProvision = users.AutoProvision,
                DefaultRoleName = users.DefaultRoleName,
                HostClaimMappings = users.HostClaimMappings
                    .OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => new McpHostClaimMappingConfiguration(x.Key, ClaimTypesOf(x.Value)))
                    .ToArray()
            },
            Systems = callers.Systems
                .OrderBy(x => x.Name, StringComparer.Ordinal)
                .Select(x => new McpSystemCallerConfiguration
                {
                    Name = x.Name,
                    ClientId = x.ClientId,
                    ObjectId = x.ObjectId,
                    ProjectIds = Sorted(x.ProjectIds),
                    Scope = x.Scope.ToString(),
                    HostClaimTypes = ClaimTypesOf(x.HostClaims)
                })
                .ToArray()
        };

        return Task.FromResult(result);
    }

    private static string[] Sorted(IEnumerable<string> values)
    {
        return values
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static int[] Sorted(IEnumerable<int> values)
    {
        return values
            .Distinct()
            .Order()
            .ToArray();
    }

    // The claim types only: a claim's value is the permission it grants in the host and is not shown.
    private static string[] ClaimTypesOf(IEnumerable<McpHostClaimOptions>? claims)
    {
        return Sorted((claims ?? []).Select(x => x.Type));
    }
}

/// <summary>
/// Who may call MCP with a bearer token, as the deployment configured it (<c>Beacon:Mcp:Callers</c> and the bearer
/// validation), read only: nothing here can be changed through Beacon. For an Auditor or a SecurityAdmin.
/// </summary>
[ProjectScopeExempt("security configuration, read by an Auditor or a SecurityAdmin", Policy = BeaconPermissions.AuditorOrSecurityAdminPolicy)]
public record GetMcpCallerConfigurationQuery : IRequest<GetMcpCallerConfigurationResult>;

public record GetMcpCallerConfigurationResult
{
    /// <summary>False when the host registered its own caller mapper: these settings then decide nothing.</summary>
    public bool InEffect { get; init; }

    /// <summary>Whether bearer tokens are accepted at all.</summary>
    public bool BearerEnabled { get; init; }

    public string[] Issuers { get; init; } = [];

    public string[] Audiences { get; init; } = [];

    /// <summary>Entra tenant ids whose tokens may be mapped to a caller; a token of any other tenant is refused.</summary>
    public string[] AllowedTenants { get; init; } = [];

    /// <summary>
    /// The OpenID Connect provider whose users are the callers instead of Entra's (<c>Beacon:Mcp:Callers:Oidc</c>); null
    /// for Entra, whose tenants <see cref="AllowedTenants"/> lists.
    /// </summary>
    public McpOidcCallerConfiguration? Oidc { get; init; }

    public McpUserCallerConfiguration Users { get; init; } = new();

    public McpSystemCallerConfiguration[] Systems { get; init; } = [];
}

public record McpOidcCallerConfiguration
{
    public string Authority { get; init; } = string.Empty;

    public string[] RequiredScopes { get; init; } = [];

    /// <summary>The clients whose tokens are accepted; empty with <see cref="AllowAnyClient"/>.</summary>
    public string[] AllowedClientIds { get; init; } = [];

    public bool AllowAnyClient { get; init; }

    public string SubjectClaim { get; init; } = string.Empty;

    /// <summary>The claim role keys are matched against; null reads no role.</summary>
    public string? RolesClaim { get; init; }

    /// <summary>The claim group keys are matched against; null reads no group.</summary>
    public string? GroupsClaim { get; init; }
}

public record McpUserCallerConfiguration
{
    public bool Enabled { get; init; }

    public string[] RequiredRoles { get; init; } = [];

    public string[] RequiredGroups { get; init; } = [];

    public bool AllowAnyTenantUser { get; init; }

    /// <summary>Projects every admitted user gets.</summary>
    public int[] ProjectIds { get; init; } = [];

    public McpGroupProjectsConfiguration[] GroupProjects { get; init; } = [];

    public McpAccessMappingConfiguration[] AccessMappings { get; init; } = [];

    /// <summary><c>Off</c>, <c>Additive</c> or <c>Managed</c>.</summary>
    public string ManageMembership { get; init; } = nameof(McpMembershipManagement.Off);

    /// <summary><c>Read</c> or <c>Execute</c>.</summary>
    public string Scope { get; init; } = nameof(McpCallerScope.Execute);

    public bool AutoProvision { get; init; }

    public string DefaultRoleName { get; init; } = string.Empty;

    public McpHostClaimMappingConfiguration[] HostClaimMappings { get; init; } = [];
}

/// <param name="Key">An Entra app role value or group object id.</param>
public record McpGroupProjectsConfiguration(string Key, int[] ProjectIds);

/// <param name="Key">An Entra app role value or group object id.</param>
/// <param name="GlobalRole"><c>Viewer</c>, <c>Editor</c> or none.</param>
public record McpAccessMappingConfiguration(string Key, string? GlobalRole, McpAccessMappingProject[] Projects);

/// <param name="ProjectId">The project id as configured.</param>
/// <param name="Role"><c>Viewer</c> or <c>Editor</c>.</param>
public record McpAccessMappingProject(string ProjectId, string Role);

/// <param name="Key">An Entra app role value or group object id.</param>
/// <param name="ClaimTypes">The types of the host claims the key gives; their values are not shown.</param>
public record McpHostClaimMappingConfiguration(string Key, string[] ClaimTypes);

public record McpSystemCallerConfiguration
{
    public string Name { get; init; } = string.Empty;

    public string? ClientId { get; init; }

    public string? ObjectId { get; init; }

    public int[] ProjectIds { get; init; } = [];

    /// <summary><c>Read</c> or <c>Execute</c>.</summary>
    public string Scope { get; init; } = nameof(McpCallerScope.Execute);

    /// <summary>The types of the host claims the system gets; their values are not shown.</summary>
    public string[] HostClaimTypes { get; init; } = [];
}
