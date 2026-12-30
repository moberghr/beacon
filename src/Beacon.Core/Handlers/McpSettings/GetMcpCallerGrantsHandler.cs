using System.Globalization;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Mcp;

namespace Beacon.Core.Handlers.McpSettings;

internal sealed class GetMcpCallerGrantsHandler(
    IOptions<McpCallerOptions> callerOptions,
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconPermissionAccessor permissionAccessor)
    : IRequestHandler<GetMcpCallerGrantsQuery, GetMcpCallerGrantsResult>
{
    public async Task<GetMcpCallerGrantsResult> HandleAsync(GetMcpCallerGrantsQuery request, CancellationToken cancellationToken)
    {
        var users = callerOptions.Value.Users;

        // Read from the store, never this process's copy: the editor saves the whole list back, so it must start from
        // what is stored now, with the version a save is checked against.
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var version = await McpCallerGrantRules.ReadVersionAsync(context, cancellationToken);
        var rows = await context.AppSettings
            .AsNoTracking()
            .WhereGrantRows()
            .OrderBy(x => x.Key)
            .ThenBy(x => x.Id)
            .Select(x =>
                new
                {
                    x.Key,
                    x.Value
                })
            .ToListAsync(cancellationToken);
        var (stored, unreadable) = McpCallerGrantRules.Read(rows.Select(x => (x.Key, x.Value)));
        var permissions = await permissionAccessor.GetCurrentAsync(cancellationToken);

        return new GetMcpCallerGrantsResult
        {
            CanEdit = permissions.IsAdmin,
            ManageMembership = users.ManageMembership.ToString(),
            UnreadableEntries = unreadable,
            Version = version,
            Configured = new McpCallerGrantSet(
                users.GroupProjects
                    .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new McpGroupProjectsConfiguration(x.Key, Sorted(x.Value)))
                    .ToArray(),
                users.AccessMappings
                    .Where(x => x.Value != null)
                    .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new McpAccessMappingConfiguration(
                        x.Key,
                        x.Value.GlobalRole,
                        (x.Value.Projects ?? [])
                            .OrderBy(y => y.Key, StringComparer.Ordinal)
                            .Select(y => new McpAccessMappingProject(y.Key, y.Value))
                            .ToArray()))
                    .ToArray()),
            Stored = new McpCallerGrantSet(
                stored.GroupProjects
                    .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new McpGroupProjectsConfiguration(x.Key, x.Value.ToArray()))
                    .ToArray(),
                stored.AccessMappings
                    .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new McpAccessMappingConfiguration(
                        x.Key,
                        x.Value.GlobalRole,
                        x.Value.Projects
                            .OrderBy(y => y.Key)
                            .Select(y => new McpAccessMappingProject(y.Key.ToString(CultureInfo.InvariantCulture), y.Value))
                            .ToArray()))
                    .ToArray())
        };
    }

    private static int[] Sorted(IEnumerable<int>? projectIds)
    {
        return (projectIds ?? [])
            .Distinct()
            .Order()
            .ToArray();
    }
}

/// <summary>
/// The project grants of MCP user callers: the ones the deployment configures (read only) and the ones stored in
/// Beacon, which add to them. For an Auditor or a SecurityAdmin; only an Admin changes the stored ones
/// (<see cref="UpdateMcpCallerGrantsCommand"/>).
/// </summary>
[ProjectScopeExempt("security configuration, read by an Auditor or a SecurityAdmin", Policy = BeaconPermissions.AuditorOrSecurityAdminPolicy)]
public record GetMcpCallerGrantsQuery : IRequest<GetMcpCallerGrantsResult>;

public record GetMcpCallerGrantsResult
{
    /// <summary>True for an Admin: only an Admin may save the stored grants.</summary>
    public bool CanEdit { get; init; }

    /// <summary>Off, Additive or Managed. While Off, access mappings write nothing.</summary>
    public string ManageMembership { get; init; } = string.Empty;

    /// <summary>Stored entries Beacon could not read: they grant nothing and are in neither list. A save removes them.</summary>
    public int UnreadableEntries { get; init; }

    /// <summary>What a save sends back as <c>ExpectedVersion</c>: it moves with every save of the grants.</summary>
    public int Version { get; init; }

    public McpCallerGrantSet Configured { get; init; } = new([], []);

    public McpCallerGrantSet Stored { get; init; } = new([], []);
}

public record McpCallerGrantSet(
    IReadOnlyList<McpGroupProjectsConfiguration> GroupProjects,
    IReadOnlyList<McpAccessMappingConfiguration> AccessMappings);
