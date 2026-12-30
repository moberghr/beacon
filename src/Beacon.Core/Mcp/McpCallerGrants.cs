using System.Globalization;
using System.Text.Json;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.Mcp;

/// <summary>
/// Project grants for MCP user callers that an Admin stored in Beacon, next to the ones the deployment configures
/// under <c>Beacon:Mcp:Callers:Users</c>. Stored grants only add: the configured entries always stay in force.
/// A key is an Entra app role value or a group object id, compared without regard to case.
/// </summary>
public sealed record McpCallerGrants(
    IReadOnlyDictionary<string, IReadOnlyList<int>> GroupProjects,
    IReadOnlyDictionary<string, McpCallerAccessGrant> AccessMappings)
{
    public static readonly McpCallerGrants None = new(
        new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, McpCallerAccessGrant>(StringComparer.OrdinalIgnoreCase));

    public bool IsEmpty => GroupProjects.Count == 0 && AccessMappings.Count == 0;

    /// <summary>Stored entries that could not be read: they grant nothing and are in neither list.</summary>
    public int UnreadableEntries { get; init; }
}

/// <summary>What one stored access mapping gives: a global role or none, and a role per project (Viewer or Editor).</summary>
public sealed record McpCallerAccessGrant(string? GlobalRole, IReadOnlyDictionary<int, string> Projects);

/// <summary>
/// How stored grants are kept (one <c>AppSettings</c> row per entry: a value holds
/// <see cref="MaxValueLength"/> characters), checked and combined with the configured ones.
/// </summary>
internal static class McpCallerGrantRules
{
    public const string Category = "McpCallerGrants";
    public const string GroupProjectsKeyPrefix = "Mcp.CallerGrants.Projects:";
    public const string AccessMappingKeyPrefix = "Mcp.CallerGrants.Access:";

    public const int MaxEntriesPerList = 200;
    public const int MaxKeyLength = 160;
    public const int MaxValueLength = 2000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The grant rows of the settings table: the two entry kinds and nothing else kept under the category.</summary>
    public static IQueryable<AppSetting> WhereGrantRows(this IQueryable<AppSetting> settings)
    {
        return settings
            .Where(x => x.Category == Category)
            .Where(x => x.Key.StartsWith(GroupProjectsKeyPrefix) || x.Key.StartsWith(AccessMappingKeyPrefix));
    }

    /// <summary>
    /// A number that moves with every save of the grants: the highest settings-history id of a grant entry, 0 before the
    /// first save. A save names the version its editor loaded, so one made on outdated grants is refused.
    /// </summary>
    public static async Task<int> ReadVersionAsync(BeaconContext context, CancellationToken cancellationToken)
    {
        return await context.AppSettingHistory
            .Where(x => x.SettingKey.StartsWith(GroupProjectsKeyPrefix) || x.SettingKey.StartsWith(AccessMappingKeyPrefix))
            .MaxAsync(x => (int?)x.Id, cancellationToken) ?? 0;
    }

    public static string GroupProjectsSettingKey(string key) => GroupProjectsKeyPrefix + key;

    public static string AccessMappingSettingKey(string key) => AccessMappingKeyPrefix + key;

    /// <summary>
    /// The grants as they are stored: keys trimmed, project ids distinct and in order, role names canonical. Throws
    /// <see cref="InvalidOperationException"/> naming the entry for anything that could not be stored or would grant
    /// more than Viewer or Editor.
    /// </summary>
    public static McpCallerGrants Normalise(
        IReadOnlyDictionary<string, IReadOnlyList<int>>? groupProjects,
        IReadOnlyDictionary<string, McpCallerAccessGrant>? accessMappings)
    {
        groupProjects ??= McpCallerGrants.None.GroupProjects;
        accessMappings ??= McpCallerGrants.None.AccessMappings;

        if (groupProjects.Count > MaxEntriesPerList || accessMappings.Count > MaxEntriesPerList)
        {
            throw new InvalidOperationException($"At most {MaxEntriesPerList} entries can be stored per list.");
        }

        var projects = new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawKey, ids) in groupProjects)
        {
            var key = KeyOf(rawKey);
            if (ids == null || ids.Count == 0)
            {
                throw new InvalidOperationException($"The entry '{key}' names no project.");
            }

            if (ids.Any(x => x <= 0))
            {
                throw new InvalidOperationException($"The entry '{key}' names a project id that is not a positive number.");
            }

            var normalised = ids
                .Distinct()
                .Order()
                .ToList();
            EnsureFits(key, WriteProjects(normalised));
            if (!projects.TryAdd(key, normalised))
            {
                throw new InvalidOperationException($"The key '{key}' is listed more than once (keys differ only in case or repeat).");
            }
        }

        var mappings = new Dictionary<string, McpCallerAccessGrant>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawKey, mapping) in accessMappings)
        {
            var key = KeyOf(rawKey);
            var normalised = NormaliseMapping(key, mapping);
            EnsureFits(key, WriteAccess(normalised));
            if (!mappings.TryAdd(key, normalised))
            {
                throw new InvalidOperationException($"The key '{key}' is listed more than once (keys differ only in case or repeat).");
            }
        }

        return new McpCallerGrants(projects, mappings);
    }

    public static string WriteProjects(IReadOnlyList<int> projectIds)
    {
        return JsonSerializer.Serialize(projectIds, Json);
    }

    public static string WriteAccess(McpCallerAccessGrant mapping)
    {
        var projects = mapping.Projects
            .OrderBy(x => x.Key)
            .ToDictionary(x => x.Key.ToString(CultureInfo.InvariantCulture), x => x.Value);

        return JsonSerializer.Serialize(new StoredAccess(mapping.GlobalRole, projects), Json);
    }

    /// <summary>
    /// The stored rows as grants. A row that cannot be read, or that would not pass <see cref="Normalise"/>, is left
    /// out and counted: an unreadable entry never grants.
    /// </summary>
    public static (McpCallerGrants Grants, int Unreadable) Read(IEnumerable<(string Key, string? Value)> rows)
    {
        var projects = new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase);
        var mappings = new Dictionary<string, McpCallerAccessGrant>(StringComparer.OrdinalIgnoreCase);
        var unreadable = 0;

        foreach (var (settingKey, value) in rows)
        {
            if (settingKey.StartsWith(GroupProjectsKeyPrefix, StringComparison.Ordinal))
            {
                var key = settingKey[GroupProjectsKeyPrefix.Length..];
                var entry = TryReadProjects(key, value);
                if (entry == null || !projects.TryAdd(key, entry))
                {
                    unreadable++;
                }
            }
            else if (settingKey.StartsWith(AccessMappingKeyPrefix, StringComparison.Ordinal))
            {
                var key = settingKey[AccessMappingKeyPrefix.Length..];
                var entry = TryReadAccess(key, value);
                if (entry == null || !mappings.TryAdd(key, entry))
                {
                    unreadable++;
                }
            }
        }

        return (new McpCallerGrants(projects, mappings), unreadable);
    }

    /// <summary>
    /// The configured user options with the stored grants added: for a key in both, the project ids together and,
    /// per global role and project, the higher of Viewer and Editor. The configured options are never changed; with
    /// nothing stored they are returned as they are.
    /// </summary>
    public static McpUserCallerOptions Merge(McpUserCallerOptions configured, McpCallerGrants stored)
    {
        if (stored.IsEmpty)
        {
            return configured;
        }

        var groupProjects = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, ids) in configured.GroupProjects)
        {
            AddProjects(groupProjects, key, ids ?? []);
        }

        foreach (var (key, ids) in stored.GroupProjects)
        {
            AddProjects(groupProjects, key, ids);
        }

        var accessMappings = new Dictionary<string, McpAccessMappingOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, mapping) in configured.AccessMappings)
        {
            accessMappings[key] = Combine(accessMappings.GetValueOrDefault(key), mapping);
        }

        foreach (var (key, mapping) in stored.AccessMappings)
        {
            var asOptions = new McpAccessMappingOptions
            {
                GlobalRole = mapping.GlobalRole,
                Projects = mapping.Projects.ToDictionary(x => x.Key.ToString(CultureInfo.InvariantCulture), x => x.Value)
            };
            accessMappings[key] = Combine(accessMappings.GetValueOrDefault(key), asOptions);
        }

        return new McpUserCallerOptions
        {
            Enabled = configured.Enabled,
            RequiredRoles = configured.RequiredRoles,
            RequiredGroups = configured.RequiredGroups,
            AllowAnyTenantUser = configured.AllowAnyTenantUser,
            ProjectIds = configured.ProjectIds,
            GroupProjects = groupProjects,
            HostClaimMappings = configured.HostClaimMappings,
            AccessMappings = accessMappings,
            ManageMembership = configured.ManageMembership,
            Scope = configured.Scope,
            MaxDocumentAudience = configured.MaxDocumentAudience,
            AutoProvision = configured.AutoProvision,
            DefaultRoleName = configured.DefaultRoleName
        };
    }

    private static string KeyOf(string? rawKey)
    {
        var key = rawKey?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException("An entry has an empty key: a key is an Entra app role value or a group object id.");
        }

        if (key.Length > MaxKeyLength)
        {
            throw new InvalidOperationException($"A key is longer than {MaxKeyLength} characters.");
        }

        if (key.Contains(':') || key.Any(char.IsControl))
        {
            throw new InvalidOperationException($"The key '{key}' contains ':' or a control character.");
        }

        return key;
    }

    private static McpCallerAccessGrant NormaliseMapping(string key, McpCallerAccessGrant? mapping)
    {
        var hasGlobalRole = !string.IsNullOrWhiteSpace(mapping?.GlobalRole);
        var globalRole = ExternalAccessMappings.GlobalRoleOf(mapping?.GlobalRole);
        if (hasGlobalRole && globalRole == null)
        {
            throw new InvalidOperationException($"The entry '{key}' has a global role other than Viewer or Editor.");
        }

        var projects = new SortedDictionary<int, string>();
        foreach (var (projectId, roleName) in mapping?.Projects ?? new Dictionary<int, string>())
        {
            if (projectId <= 0)
            {
                throw new InvalidOperationException($"The entry '{key}' names a project id that is not a positive number.");
            }

            var role = ExternalAccessMappings.ProjectRoleOf(roleName);
            if (role == null)
            {
                throw new InvalidOperationException($"The entry '{key}' has a project role other than Viewer or Editor.");
            }

            projects[projectId] = role.Value.ToString();
        }

        if (globalRole == null && projects.Count == 0)
        {
            throw new InvalidOperationException($"The entry '{key}' grants nothing: give it a global role or a project role.");
        }

        return new McpCallerAccessGrant(globalRole, projects);
    }

    private static void EnsureFits(string key, string value)
    {
        if (value.Length > MaxValueLength)
        {
            throw new InvalidOperationException($"The entry '{key}' names too many projects to be stored; split it over several keys.");
        }
    }

    private static IReadOnlyList<int>? TryReadProjects(string key, string? value)
    {
        try
        {
            var ids = JsonSerializer.Deserialize<List<int>>(value ?? string.Empty, Json);
            var grants = Normalise(
                new Dictionary<string, IReadOnlyList<int>> { [key] = ids ?? [] },
                null);

            return grants.GroupProjects.Values.Single();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static McpCallerAccessGrant? TryReadAccess(string key, string? value)
    {
        try
        {
            var stored = JsonSerializer.Deserialize<StoredAccess>(value ?? string.Empty, Json);
            if (stored == null)
            {
                return null;
            }

            var projects = new Dictionary<int, string>();
            foreach (var (projectKey, role) in stored.Projects ?? [])
            {
                var projectId = ExternalAccessMappings.ProjectIdOf(projectKey);
                if (projectId == null)
                {
                    return null;
                }

                projects[projectId.Value] = role;
            }

            var grants = Normalise(
                null,
                new Dictionary<string, McpCallerAccessGrant> { [key] = new(stored.GlobalRole, projects) });

            return grants.AccessMappings.Values.Single();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static void AddProjects(Dictionary<string, List<int>> target, string key, IEnumerable<int> ids)
    {
        if (!target.TryGetValue(key, out var list))
        {
            list = [];
            target[key] = list;
        }

        foreach (var id in ids)
        {
            if (!list.Contains(id))
            {
                list.Add(id);
            }
        }
    }

    // The higher global role, and per project the higher role. A value the readers do not understand is kept as it is
    // (they leave it out), unless a readable one is there for the same project.
    private static McpAccessMappingOptions Combine(McpAccessMappingOptions? first, McpAccessMappingOptions? second)
    {
        if (first == null)
        {
            return second ?? new McpAccessMappingOptions();
        }

        if (second == null)
        {
            return first;
        }

        var firstRole = ExternalAccessMappings.GlobalRoleOf(first.GlobalRole);
        var secondRole = ExternalAccessMappings.GlobalRoleOf(second.GlobalRole);
        var projects = new Dictionary<string, string>(first.Projects ?? [], StringComparer.Ordinal);

        foreach (var (projectKey, roleName) in second.Projects ?? [])
        {
            var projectId = ExternalAccessMappings.ProjectIdOf(projectKey);
            var existingKey = projectId == null
                ? null
                : projects.Keys.FirstOrDefault(x => ExternalAccessMappings.ProjectIdOf(x) == projectId);

            if (existingKey == null)
            {
                projects[projectKey] = roleName;
                continue;
            }

            var existing = ExternalAccessMappings.ProjectRoleOf(projects[existingKey]);
            var added = ExternalAccessMappings.ProjectRoleOf(roleName);
            if (added != null && (existing == null || added.Value > existing.Value))
            {
                projects[existingKey] = roleName;
            }
        }

        return new McpAccessMappingOptions
        {
            GlobalRole = ExternalAccessMappings.LevelOf(secondRole) > ExternalAccessMappings.LevelOf(firstRole)
                ? second.GlobalRole
                : first.GlobalRole,
            Projects = projects
        };
    }

    private sealed record StoredAccess(string? GlobalRole, Dictionary<string, string>? Projects);
}
