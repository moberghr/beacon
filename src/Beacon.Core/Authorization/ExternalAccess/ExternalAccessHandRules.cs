using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Models;

namespace Beacon.Core.Authorization.ExternalAccess;

/// <summary>
/// What a person may change by hand on a member row or role the identity-provider access mappings wrote, while
/// <see cref="McpUserCallerOptions.ManageMembership"/> is on. With the mode off every row is changed as any other.
/// <list type="bullet">
/// <item>Managed: the role of such a member row cannot be changed (the next call would undo it).</item>
/// <item>Additive: it can, and the row becomes a manual one.</item>
/// <item>Either mode: such a member row or role cannot be removed while a configured mapping still names its project
/// or role, because the token would grant it again; once none does, it is removed as any other. A live Admin may
/// remove it anyway (<c>forced</c>), for a row the mappings can no longer remove (a token over the group limit reads
/// as Additive); if the user's token still carries the mapped role or group, the next call writes it again.</item>
/// </list>
/// </summary>
internal static class ExternalAccessHandRules
{
    public const string ManagedMessage =
        "This membership comes from the identity provider and is managed there: change the user's role or group in the identity provider, or the access mapping.";

    public const string RemovalMessage =
        "This comes from an identity provider access mapping and would be granted again on the user's next call: remove the user's role or group in the identity provider, or the access mapping.";

    public const string ForceMessage = "Only an Admin can remove access that an identity provider access mapping still gives.";

    /// <summary>
    /// Where the member's row came from. Read only while the mode is on: with it off no rule depends on it, and a
    /// missing row counts as manual (the handlers answer for it).
    /// </summary>
    public static async Task<ProjectMemberSource> MemberSourceAsync(
        BeaconContext context,
        McpUserCallerOptions? users,
        int projectId,
        int userId,
        CancellationToken cancellationToken)
    {
        if (users == null || users.ManageMembership == McpMembershipManagement.Off)
        {
            return ProjectMemberSource.Manual;
        }

        return await context.ProjectMembers
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.UserId == userId)
            .Select(x => x.Source)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public static bool MayChangeMemberRole(McpUserCallerOptions? users, ProjectMemberSource source)
    {
        return source != ProjectMemberSource.IdentityProvider
            || users == null
            || users.ManageMembership != McpMembershipManagement.Managed;
    }

    /// <param name="forced">A live Admin's removal anyway (<see cref="EnsureMayForce"/>): no hand rule holds it.</param>
    public static bool MayRemoveMember(McpUserCallerOptions? users, ProjectMemberSource source, int projectId, bool forced = false)
    {
        return forced
            || source != ProjectMemberSource.IdentityProvider
            || users == null
            || users.ManageMembership == McpMembershipManagement.Off
            || !ExternalAccessMappings.NamesProject(users, projectId);
    }

    /// <summary>
    /// The member rows a hand change of the role may write: every row, or under Managed only those the mappings did
    /// not write. Part of the update's own statement, so a row the mappings write between the handler's check and
    /// its update is left alone.
    /// </summary>
    public static IQueryable<ProjectMember> WhereRoleMayBeChangedByHand(this IQueryable<ProjectMember> members, McpUserCallerOptions? users)
    {
        return MayChangeMemberRole(users, ProjectMemberSource.IdentityProvider)
            ? members
            : members.Where(x => x.Source != ProjectMemberSource.IdentityProvider);
    }

    /// <summary>The member rows a hand removal may delete, in the delete's own statement (see <see cref="WhereRoleMayBeChangedByHand"/>).</summary>
    public static IQueryable<ProjectMember> WhereMayBeRemovedByHand(
        this IQueryable<ProjectMember> members,
        McpUserCallerOptions? users,
        int projectId,
        bool forced = false)
    {
        return MayRemoveMember(users, ProjectMemberSource.IdentityProvider, projectId, forced)
            ? members
            : members.Where(x => x.Source != ProjectMemberSource.IdentityProvider);
    }

    /// <summary>
    /// The global role names a hand removal is refused for: those a configured mapping gives, while the mode is on; none
    /// for a live Admin's removal anyway (<paramref name="forced"/>).
    /// </summary>
    public static List<string> ProtectedGlobalRoles(McpUserCallerOptions? users, bool forced = false)
    {
        if (forced || users == null || users.ManageMembership == McpMembershipManagement.Off)
        {
            return [];
        }

        return new[] { Services.RoleService.RoleNames.Viewer, Services.RoleService.RoleNames.Editor }
            .Where(x => ExternalAccessMappings.NamesGlobalRole(users, x))
            .ToList();
    }

    public static void EnsureMayChangeMemberRole(McpUserCallerOptions? users, ProjectMemberSource source)
    {
        if (!MayChangeMemberRole(users, source))
        {
            throw new BeaconConflictException(ManagedMessage);
        }
    }

    public static void EnsureMayRemoveMember(McpUserCallerOptions? users, ProjectMemberSource source, int projectId, bool forced = false)
    {
        if (!MayRemoveMember(users, source, projectId, forced))
        {
            throw new BeaconConflictException(RemovalMessage);
        }
    }

    /// <summary>
    /// Refuses a removal anyway (403) to a caller who is not an Admin now: <paramref name="permissions"/> are the
    /// caller's live ones (<see cref="IBeaconPermissionAccessor"/>, read from the roles the user holds in the store),
    /// never the role claims its session was signed in with. API keys and MCP callers are never Admins.
    /// </summary>
    public static void EnsureMayForce(
        BeaconPermissionSet permissions,
        BeaconActor actor,
        ILogger logger,
        string resource,
        int resourceId)
    {
        if (!permissions.IsAdmin)
        {
            throw AccessRefusal.Of(logger, actor, resource, resourceId, ForceMessage);
        }
    }
}
