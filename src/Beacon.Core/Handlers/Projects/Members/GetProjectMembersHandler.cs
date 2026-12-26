using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Helpers;
using Beacon.Core.Mcp;

namespace Beacon.Core.Handlers.Projects.Members;

internal sealed class GetProjectMembersHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IProjectAccessEvaluator projectAccess,
    IProjectMembershipSource membershipSource,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<RoleMappingOptions> roleMapping,
    ILogger<GetProjectMembersHandler> logger,
    IOptions<McpCallerOptions>? callerOptions = null,
    IMcpCallerGrantsProvider? callerGrants = null)
    : IRequestHandler<GetProjectMembersQuery, PagedList<ProjectMemberEntry>>
{
    public async Task<PagedList<ProjectMemberEntry>> HandleAsync(GetProjectMembersQuery request, CancellationToken cancellationToken)
    {
        ProjectMembershipRules.EnsureManagedByBeacon(membershipSource);

        var scope = await projectAccess.GetScopeAsync(cancellationToken);
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        var permissions = await permissionAccessor.GetCurrentAsync(cancellationToken);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await ProjectMembershipRules.RequireMembershipAdministrationAsync(
            context,
            scope,
            permissions,
            request.ProjectId,
            null,
            actor,
            logger,
            cancellationToken);

        // Display names only (never the user name or e-mail). A disabled or archived member is listed: the row grants
        // nothing until removed.
        var page = await context.ProjectMembers
            .IgnoreQueryFilters()
            .Where(x => x.ProjectId == request.ProjectId)
            .Select(x =>
                new MemberRow
                {
                    UserId = x.UserId,
                    DisplayName = x.User.DisplayName,
                    Role = x.Role,
                    Source = x.Source,
                    IsActive = x.User.IsEnabled && x.User.ArchivedTime == null,
                    AddedAt = x.CreatedTime,
                    ModifiedAt = x.ModifiedTime
                })
            .ToPagedListAsync(request, cancellationToken, defaultSort: "displayName", tiebreaker: nameof(MemberRow.UserId));

        var unchangeable = await ProjectMembershipRules.UnchangeableMembersAsync(
            context,
            scope,
            permissions,
            request.ProjectId,
            page.Items
                .Select(x => x.UserId)
                .ToList(),
            actor,
            roleMapping.Value,
            cancellationToken);

        var users = await callerGrants.UsersAsync(callerOptions, cancellationToken);

        return page.Map(x =>
            new ProjectMemberEntry(
                x.UserId,
                UserLabel.Of(x.UserId, x.DisplayName),
                x.Role,
                x.IsActive,
                x.AddedAt,
                x.ModifiedAt,
                !unchangeable.Contains(x.UserId) && ExternalAccessHandRules.MayChangeMemberRole(users, x.Source),
                x.Source,
                !unchangeable.Contains(x.UserId) && ExternalAccessHandRules.MayRemoveMember(users, x.Source, request.ProjectId),
                permissions.IsAdmin && !ExternalAccessHandRules.MayRemoveMember(users, x.Source, request.ProjectId)));
    }

    private sealed class MemberRow
    {
        public int UserId { get; init; }

        public string? DisplayName { get; init; }

        public ProjectRole Role { get; init; }

        public ProjectMemberSource Source { get; init; }

        public bool IsActive { get; init; }

        public DateTime AddedAt { get; init; }

        public DateTime? ModifiedAt { get; init; }
    }
}

/// <summary>
/// A project's members, by display name unless <c>sort</c> says otherwise. For a ProjectAdmin of the project, a UserAdmin
/// or an Admin; 409 when the host manages membership.
/// </summary>
public record GetProjectMembersQuery : ListRequest, IRequest<PagedList<ProjectMemberEntry>>, IProjectAuthorizedRequest
{
    public int ProjectId { get; init; }

    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        ProjectCheck.OrPermission(ProjectResource.Project(ProjectId), ProjectAction.ManageMembers, BeaconPermissions.UserAdmin)
    ];
}

/// <summary>
/// A member of a project, named by display name (or "User {id}" without one). <c>IsActive</c> is false for a disabled or
/// archived user, whose row grants nothing. <c>CanChange</c> is false when the caller may not change or remove the
/// membership: a UserAdmin who is neither a ProjectAdmin of the project nor an Admin never changes their own nor that of
/// an Admin, a super admin or a functional role holder. <c>CanForceRemove</c> is true only for a membership an identity
/// provider access mapping still gives (so <c>CanRemove</c> is false) and a caller who is an Admin now: it may be removed
/// anyway (<see cref="RemoveProjectMemberCommand.Force"/>), and the user's next call may write it again.
/// </summary>
public record ProjectMemberEntry(
    int UserId,
    string DisplayName,
    ProjectRole Role,
    bool IsActive,
    DateTime AddedAt,
    DateTime? ModifiedAt,
    bool CanChange,
    ProjectMemberSource Source = ProjectMemberSource.Manual,
    bool CanRemove = true,
    bool CanForceRemove = false);
