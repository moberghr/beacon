using Beacon.Core.Configuration;
using Beacon.Core.Services;

namespace Beacon.Core.Authorization.ExternalAccess;

/// <summary>
/// What a reconciliation writes for one user: the difference between what the token's mappings give and the rows the
/// mappings created earlier. Pure: no database, so the rules are tested here.
/// <list type="bullet">
/// <item>Only <see cref="RoleGrantSource.IdentityProvider"/> role rows and
/// <see cref="ProjectMemberSource.IdentityProvider"/> member rows are ever changed or removed.</item>
/// <item>A manual member row stands whatever the mapping says, and nothing is added beside it.</item>
/// <item>A user who holds the Admin role (or is the super admin) is left alone entirely.</item>
/// <item>Additive adds and raises; Managed also lowers and removes.</item>
/// </list>
/// </summary>
internal sealed record ExternalAccessPlan(
    string? RoleToAdd,
    IReadOnlyList<ExternalAccessRoleRow> RolesToRemove,
    IReadOnlyList<ExternalAccessMemberChange> MembersToAdd,
    IReadOnlyList<ExternalAccessMemberChange> MembersToChange,
    IReadOnlyList<ExternalAccessMemberRow> MembersToRemove,
    IReadOnlyList<int> SkippedProjectIds)
{
    public static readonly ExternalAccessPlan Nothing = new(null, [], [], [], [], []);

    public bool ChangesRoles => RoleToAdd != null || RolesToRemove.Count > 0;

    public bool IsEmpty => !ChangesRoles && MembersToAdd.Count == 0 && MembersToChange.Count == 0 && MembersToRemove.Count == 0;

    /// <param name="mode">Additive or Managed. The caller passes Additive for a token whose groups are not known.</param>
    /// <param name="reconcileMembers">False where Beacon does not manage membership: no member row is planned.</param>
    /// <param name="liveProjectIds">The mapped projects that exist; a mapped project that does not is skipped.</param>
    public static ExternalAccessPlan Compute(
        McpMembershipManagement mode,
        ExternalAccessGrant grant,
        bool isAdmin,
        IReadOnlyList<ExternalAccessRoleRow> roles,
        IReadOnlyList<ExternalAccessMemberRow> members,
        bool reconcileMembers,
        IReadOnlySet<int> liveProjectIds)
    {
        if (mode == McpMembershipManagement.Off || isAdmin)
        {
            return Nothing;
        }

        var managed = mode == McpMembershipManagement.Managed;

        // Global role. The mappings' own rows for any other role than the one granted go in Managed mode; the granted
        // role is added unless a row that stays already gives as much (the provisioned default role is such a floor).
        var rolesToRemove = managed
            ? roles
                .Where(x => x.Source == RoleGrantSource.IdentityProvider)
                .Where(x => !string.Equals(x.Name, grant.GlobalRole, StringComparison.OrdinalIgnoreCase))
                .ToList()
            : [];
        var levelKept = roles
            .Except(rolesToRemove)
            .Select(x => x.Level)
            .DefaultIfEmpty(0)
            .Max();
        var roleToAdd = grant.GlobalRole != null && ExternalAccessMappings.LevelOf(grant.GlobalRole) > levelKept
            ? grant.GlobalRole
            : null;

        if (!reconcileMembers)
        {
            return new ExternalAccessPlan(roleToAdd, rolesToRemove, [], [], [], []);
        }

        var membersToAdd = new List<ExternalAccessMemberChange>();
        var membersToChange = new List<ExternalAccessMemberChange>();
        var membersToRemove = new List<ExternalAccessMemberRow>();
        var skipped = new List<int>();
        var rowByProject = members.ToDictionary(x => x.ProjectId);

        foreach (var (projectId, role) in grant.Projects.OrderBy(x => x.Key))
        {
            if (!rowByProject.TryGetValue(projectId, out var row))
            {
                if (liveProjectIds.Contains(projectId))
                {
                    membersToAdd.Add(new ExternalAccessMemberChange(projectId, null, role));
                }
                else
                {
                    skipped.Add(projectId);
                }

                continue;
            }

            if (row.Source != ProjectMemberSource.IdentityProvider || row.Role == role)
            {
                continue;
            }

            if (role > row.Role || managed)
            {
                membersToChange.Add(new ExternalAccessMemberChange(projectId, row.Role, role));
            }
        }

        if (managed)
        {
            membersToRemove.AddRange(members
                .Where(x => x.Source == ProjectMemberSource.IdentityProvider)
                .Where(x => !grant.Projects.ContainsKey(x.ProjectId))
                .OrderBy(x => x.ProjectId));
        }

        return new ExternalAccessPlan(roleToAdd, rolesToRemove, membersToAdd, membersToChange, membersToRemove, skipped);
    }

    /// <summary>The highest role level the user holds once the plan is applied.</summary>
    public int LevelAfter(IReadOnlyList<ExternalAccessRoleRow> roles)
    {
        return roles
            .Except(RolesToRemove)
            .Select(x => x.Level)
            .Append(ExternalAccessMappings.LevelOf(RoleToAdd))
            .Max();
    }
}

/// <summary>A global role row the user holds.</summary>
internal sealed record ExternalAccessRoleRow(int RoleId, string Name, int Level, RoleGrantSource Source);

/// <summary>A project member row the user holds.</summary>
internal sealed record ExternalAccessMemberRow(int ProjectId, ProjectRole Role, ProjectMemberSource Source);

/// <summary>A member row to add (<c>From</c> null) or to move to another role.</summary>
internal sealed record ExternalAccessMemberChange(int ProjectId, ProjectRole? From, ProjectRole To);
