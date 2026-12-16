using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Beacon.Core.Configuration;
using Beacon.Core.Services;

namespace Beacon.Core.Authorization.ExternalAccess;

/// <summary>
/// Reads <see cref="McpUserCallerOptions.AccessMappings"/>: which keys a token holds, what they add up to, and
/// whether a mapping still names a project or a global role. Values the startup validator refuses are left out here,
/// so nothing unreadable ever grants.
/// </summary>
internal static class ExternalAccessMappings
{
    /// <summary>The configured keys the token's app roles or groups hold, in a stable order.</summary>
    public static List<string> MatchedKeys(McpUserCallerOptions users, IReadOnlySet<string> roles, IReadOnlySet<string> groups)
    {
        return users.AccessMappings.Keys
            .Where(x => roles.Contains(x) || groups.Contains(x))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>What the matched keys give together: the highest global role and, per project, the highest role.</summary>
    public static ExternalAccessGrant GrantOf(McpUserCallerOptions users, IEnumerable<string> matchedKeys)
    {
        string? globalRole = null;
        var projects = new Dictionary<int, ProjectRole>();

        foreach (var key in matchedKeys)
        {
            if (!users.AccessMappings.TryGetValue(key, out var mapping) || mapping == null)
            {
                continue;
            }

            var mappedRole = GlobalRoleOf(mapping.GlobalRole);
            if (mappedRole != null && LevelOf(mappedRole) > LevelOf(globalRole))
            {
                globalRole = mappedRole;
            }

            foreach (var (projectKey, roleName) in mapping.Projects ?? [])
            {
                var projectId = ProjectIdOf(projectKey);
                var role = ProjectRoleOf(roleName);
                if (projectId == null || role == null)
                {
                    continue;
                }

                if (!projects.TryGetValue(projectId.Value, out var current) || role.Value > current)
                {
                    projects[projectId.Value] = role.Value;
                }
            }
        }

        return new ExternalAccessGrant(globalRole, projects);
    }

    /// <summary>True while any configured mapping, matched or not, gives a role in the project.</summary>
    public static bool NamesProject(McpUserCallerOptions users, int projectId)
    {
        return users.AccessMappings.Values
            .SelectMany(x => x?.Projects?.Keys ?? Enumerable.Empty<string>())
            .Any(x => ProjectIdOf(x) == projectId);
    }

    /// <summary>True while any configured mapping, matched or not, gives the global role.</summary>
    public static bool NamesGlobalRole(McpUserCallerOptions users, string roleName)
    {
        return users.AccessMappings.Values
            .Select(x => GlobalRoleOf(x?.GlobalRole))
            .Any(x => string.Equals(x, roleName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A value that changes whenever the mode or the mappings do. A hash: it carries no key.</summary>
    public static string ConfigurationStamp(McpUserCallerOptions users)
    {
        var text = new StringBuilder().Append((int)users.ManageMembership);
        foreach (var (key, mapping) in users.AccessMappings.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            text.Append('\n').Append(key).Append('\t').Append(mapping?.GlobalRole);
            foreach (var (projectId, role) in (mapping?.Projects ?? []).OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                text.Append('\t').Append(projectId).Append('=').Append(role);
            }
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The canonical role name for <c>Viewer</c> or <c>Editor</c> (any case), else null.</summary>
    public static string? GlobalRoleOf(string? value)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, RoleService.RoleNames.Viewer, StringComparison.OrdinalIgnoreCase))
        {
            return RoleService.RoleNames.Viewer;
        }

        return string.Equals(trimmed, RoleService.RoleNames.Editor, StringComparison.OrdinalIgnoreCase)
            ? RoleService.RoleNames.Editor
            : null;
    }

    public static ProjectRole? ProjectRoleOf(string? value)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, nameof(ProjectRole.Viewer), StringComparison.OrdinalIgnoreCase))
        {
            return ProjectRole.Viewer;
        }

        return string.Equals(trimmed, nameof(ProjectRole.Editor), StringComparison.OrdinalIgnoreCase)
            ? ProjectRole.Editor
            : null;
    }

    public static int? ProjectIdOf(string? value)
    {
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : null;
    }

    public static int LevelOf(string? globalRole)
    {
        return globalRole switch
        {
            RoleService.RoleNames.Editor => RoleService.RoleLevels.Editor,
            RoleService.RoleNames.Viewer => RoleService.RoleLevels.Viewer,
            _ => 0
        };
    }
}

/// <summary>What a token's matched mappings give: a global role (Viewer or Editor) or none, and roles per project.</summary>
internal sealed record ExternalAccessGrant(string? GlobalRole, IReadOnlyDictionary<int, ProjectRole> Projects);
