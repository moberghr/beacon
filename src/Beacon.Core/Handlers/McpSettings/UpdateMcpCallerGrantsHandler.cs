using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Mcp;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.McpSettings;

internal sealed class UpdateMcpCallerGrantsHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IMcpCallerGrantsProvider grantsProvider,
    IBeaconPermissionAccessor permissionAccessor,
    IBeaconActorAccessor actorAccessor,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    ILogger<UpdateMcpCallerGrantsHandler> logger)
    : IRequestHandler<UpdateMcpCallerGrantsCommand, Unit>
{
    public const string AdminOnlyMessage = "Only an Admin can change the stored MCP caller grants.";

    public const string ChangedMessage = "The stored MCP caller grants changed since they were loaded. Reload them and make the change again.";

    public async Task<Unit> HandleAsync(UpdateMcpCallerGrantsCommand request, CancellationToken cancellationToken)
    {
        // A grant gives project data and global roles, which no functional permission gives: an Admin by live roles only.
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        var permissions = await permissionAccessor.GetCurrentAsync(cancellationToken);
        if (!permissions.IsAdmin)
        {
            throw AccessRefusal.Of(logger, actor, "MCP caller grants", null, AdminOnlyMessage);
        }

        var grants = McpCallerGrantRules.Normalise(GroupProjectsOf(request), AccessMappingsOf(request));

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureProjectsExistAsync(context, grants, cancellationToken);

        var desired = new Dictionary<string, (string Value, bool Mapping)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, ids) in grants.GroupProjects)
        {
            desired[McpCallerGrantRules.GroupProjectsSettingKey(key)] = (McpCallerGrantRules.WriteProjects(ids), false);
        }

        foreach (var (key, mapping) in grants.AccessMappings)
        {
            desired[McpCallerGrantRules.AccessMappingSettingKey(key)] = (McpCallerGrantRules.WriteAccess(mapping), true);
        }

        // The editor sends the whole list back: one that started from grants saved over since would undo that save
        // (a removed grant would return), so it is refused and the editor loads again.
        if (await McpCallerGrantRules.ReadVersionAsync(context, cancellationToken) != request.ExpectedVersion)
        {
            throw new BeaconConflictException(ChangedMessage);
        }

        var rows = await context.AppSettings
            .WhereGrantRows()
            .ToListAsync(cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var changes = new List<AppSettingHistory>();
        var counts = new ChangeCounts();
        var newRows = new List<AppSetting>();

        foreach (var row in rows)
        {
            var isMapping = row.Key.StartsWith(McpCallerGrantRules.AccessMappingKeyPrefix, StringComparison.Ordinal);
            if (!desired.Remove(row.Key, out var wanted))
            {
                changes.Add(History(row.Key, row.Value, null));
                counts.Removed(isMapping);
                context.AppSettings.Remove(row);
                continue;
            }

            if (string.Equals(row.Value, wanted.Value, StringComparison.Ordinal))
            {
                continue;
            }

            changes.Add(History(row.Key, row.Value, wanted.Value));
            counts.Changed(isMapping);
            row.Value = wanted.Value;
        }

        foreach (var (settingKey, wanted) in desired)
        {
            changes.Add(History(settingKey, null, wanted.Value));
            counts.Added(wanted.Mapping);
            newRows.Add(new AppSetting
            {
                Key = settingKey,
                Value = wanted.Value,
                Category = McpCallerGrantRules.Category,
                IsSensitive = false
            });
        }

        if (changes.Count == 0)
        {
            return Unit.Value;
        }

        var projectIds = changes
            .SelectMany(x => ProjectIdsOf(x.SettingKey, x.OldValue).Concat(ProjectIdsOf(x.SettingKey, x.NewValue)))
            .Distinct()
            .Order()
            .ToList();

        foreach (var row in newRows)
        {
            context.AppSettings.Add(row);
        }

        foreach (var change in changes)
        {
            context.AppSettingHistory.Add(change);
        }

        try
        {
            await SaveAsync(context, counts, projectIds, changes, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two saves at once: the other one added or removed the same entry first.
            throw new BeaconConflictException(ChangedMessage);
        }

        grantsProvider.Invalidate();
        logger.LogInformation(
            "MCP caller grants changed by {ActorId}: {Entries} entries",
            actor.LogId,
            changes.Count);

        AppSettingHistory History(string settingKey, string? before, string? after)
        {
            return new AppSettingHistory
            {
                SettingKey = settingKey,
                OldValue = before,
                NewValue = after,
                ChangedAt = now,
                ChangedByUserId = actor.LogId
            };
        }

        return Unit.Value;
    }

    private Task SaveAsync(
        BeaconContext context,
        ChangeCounts counts,
        List<int> projectIds,
        List<AppSettingHistory> changes,
        CancellationToken cancellationToken)
    {
        return securityAudit.SaveWithEventsAsync(
            context,
            () =>
            [
                new SecurityAuditEntry(SecurityAuditActions.McpCallerGrantsChanged)
                    .On(SecurityAuditResources.Settings, null)
                    .With(new SecurityAuditDetails()
                        .Add("groupProjectsAdded", counts.ProjectsAdded)
                        .Add("groupProjectsChanged", counts.ProjectsChanged)
                        .Add("groupProjectsRemoved", counts.ProjectsRemoved)
                        .Add("accessMappingsAdded", counts.MappingsAdded)
                        .Add("accessMappingsChanged", counts.MappingsChanged)
                        .Add("accessMappingsRemoved", counts.MappingsRemoved)
                        .Add("projectIds", projectIds)
                        .Add("historyIds", changes.Select(x => x.Id)))
            ],
            cancellationToken);
    }

    private static Dictionary<string, IReadOnlyList<int>> GroupProjectsOf(UpdateMcpCallerGrantsCommand request)
    {
        var result = new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in request.GroupProjects ?? [])
        {
            if (!result.TryAdd(entry.Key?.Trim() ?? string.Empty, entry.ProjectIds ?? []))
            {
                throw new InvalidOperationException($"The key '{entry.Key?.Trim()}' is listed more than once (keys differ only in case or repeat).");
            }
        }

        return result;
    }

    private static Dictionary<string, McpCallerAccessGrant> AccessMappingsOf(UpdateMcpCallerGrantsCommand request)
    {
        var result = new Dictionary<string, McpCallerAccessGrant>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in request.AccessMappings ?? [])
        {
            var key = entry.Key?.Trim() ?? string.Empty;
            var projects = new Dictionary<int, string>();
            foreach (var project in entry.Projects ?? [])
            {
                var projectId = ExternalAccessMappings.ProjectIdOf(project.ProjectId?.Trim());
                if (projectId == null)
                {
                    throw new InvalidOperationException($"The entry '{key}' names a project id that is not a positive number.");
                }

                if (!projects.TryAdd(projectId.Value, project.Role))
                {
                    throw new InvalidOperationException($"The entry '{key}' lists project {projectId.Value} more than once.");
                }
            }

            if (!result.TryAdd(key, new McpCallerAccessGrant(entry.GlobalRole, projects)))
            {
                throw new InvalidOperationException($"The key '{key}' is listed more than once (keys differ only in case or repeat).");
            }
        }

        return result;
    }

    // A grant names only projects that exist: an archived or unknown id would give access the day an id is reused or restored.
    private static async Task EnsureProjectsExistAsync(BeaconContext context, McpCallerGrants grants, CancellationToken cancellationToken)
    {
        var wanted = grants.GroupProjects.Values
            .SelectMany(x => x)
            .Concat(grants.AccessMappings.Values.SelectMany(x => x.Projects.Keys))
            .Distinct()
            .ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        var existing = await context.Projects
            .Where(x => wanted.Contains(x.Id))
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var missing = wanted
            .Except(existing)
            .Order()
            .ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"No project has the id {string.Join(", ", missing)}.");
        }
    }

    private static IEnumerable<int> ProjectIdsOf(string settingKey, string? value)
    {
        if (value == null)
        {
            return [];
        }

        var (grants, _) = McpCallerGrantRules.Read([(settingKey, value)]);

        return grants.GroupProjects.Values
            .SelectMany(x => x)
            .Concat(grants.AccessMappings.Values.SelectMany(x => x.Projects.Keys));
    }

    private sealed class ChangeCounts
    {
        public int ProjectsAdded { get; private set; }

        public int ProjectsChanged { get; private set; }

        public int ProjectsRemoved { get; private set; }

        public int MappingsAdded { get; private set; }

        public int MappingsChanged { get; private set; }

        public int MappingsRemoved { get; private set; }

        public void Added(bool mapping)
        {
            if (mapping)
            {
                MappingsAdded++;
                return;
            }

            ProjectsAdded++;
        }

        public void Changed(bool mapping)
        {
            if (mapping)
            {
                MappingsChanged++;
                return;
            }

            ProjectsChanged++;
        }

        public void Removed(bool mapping)
        {
            if (mapping)
            {
                MappingsRemoved++;
                return;
            }

            ProjectsRemoved++;
        }
    }
}

/// <summary>
/// Replaces the stored project grants of MCP user callers as a whole. Admin only, by live roles: a grant gives project
/// data and global roles (Viewer or Editor, never Admin, a functional role or ProjectAdmin). Stored grants add to the
/// configured ones and never replace them. Every changed entry is kept in the settings history and the save records one
/// security event (counts and ids, never a key). <c>ExpectedVersion</c> is the version the read returned: a save made on
/// grants that were saved over since is refused (409).
/// </summary>
[ProjectScopeExempt("security configuration reserved to an Admin: a grant gives project data and global roles; the named projects must exist", Policy = ProjectScopeExemptAttribute.AdminPolicy)]
public record UpdateMcpCallerGrantsCommand(
    IReadOnlyList<McpGroupProjectsConfiguration>? GroupProjects,
    IReadOnlyList<McpAccessMappingConfiguration>? AccessMappings,
    int ExpectedVersion) : IRequest<Unit>;
