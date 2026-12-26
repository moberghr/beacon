using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Mcp;

namespace Beacon.Core.Handlers.Projects.Members;

internal sealed class RemoveProjectMemberHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IProjectAccessEvaluator projectAccess,
    IProjectMembershipSource membershipSource,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<RoleMappingOptions> roleMapping,
    ISecurityAuditRecorder securityAudit,
    ILogger<RemoveProjectMemberHandler> logger,
    IOptions<McpCallerOptions>? callerOptions = null,
    IMcpCallerGrantsProvider? callerGrants = null)
    : IRequestHandler<RemoveProjectMemberCommand, Unit>
{
    public async Task<Unit> HandleAsync(RemoveProjectMemberCommand request, CancellationToken cancellationToken)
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
            request.UserId,
            actor,
            logger,
            cancellationToken,
            roleMapping.Value);

        // Removing a membership a mapping still gives, anyway: a live Admin's alone.
        if (request.Force)
        {
            ExternalAccessHandRules.EnsureMayForce(permissions, actor, logger, "project membership", request.ProjectId);
        }

        var mappedUsers = await callerGrants.UsersAsync(callerOptions, cancellationToken);
        var source = await ExternalAccessHandRules.MemberSourceAsync(context, mappedUsers, request.ProjectId, request.UserId, cancellationToken);
        ExternalAccessHandRules.EnsureMayRemoveMember(mappedUsers, source, request.ProjectId, request.Force);

        // The last-ProjectAdmin condition and the removal run in one serializable transaction.
        var removed = await ProjectMembershipRules.InSerializableTransactionAsync(
            context,
            () => securityAudit.SaveWithEventsAsync(
                context,
                () => context.ProjectMembers
                    .Where(x => x.ProjectId == request.ProjectId)
                    .Where(x => x.UserId == request.UserId)
                    .WhereMayBeRemovedByHand(mappedUsers, request.ProjectId, request.Force)
                    .WhereChangeKeepsAProjectAdmin(context, request.ProjectId, request.UserId, mayLeaveNoAdmin: scope.IsUnrestricted)
                    .ExecuteDeleteAsync(cancellationToken),
                rows => rows > 0
                    ?
                    [
                        new SecurityAuditEntry(SecurityAuditActions.MemberRemoved)
                            .On(SecurityAuditResources.Project, request.ProjectId)
                            .InProject(request.ProjectId)
                            .With(RemovedDetails(request))
                    ]
                    : [],
                cancellationToken),
            cancellationToken);

        if (removed == 0)
        {
            // The mappings may have written the row since the check above.
            var sourceNow = await ExternalAccessHandRules.MemberSourceAsync(context, mappedUsers, request.ProjectId, request.UserId, cancellationToken);
            ExternalAccessHandRules.EnsureMayRemoveMember(mappedUsers, sourceNow, request.ProjectId, request.Force);

            throw await SetProjectMemberHandler.RefusedChangeAsync(context, request.ProjectId, request.UserId, cancellationToken);
        }

        logger.LogInformation(
            ProjectAccessEvents.MemberRemoved,
            "Project member removed: project {ProjectId}, user {MemberUserId}, by user {ActorId}",
            request.ProjectId,
            request.UserId,
            actor.LogId);

        return Unit.Value;
    }

    // Ids and a flag only: a removal anyway says so.
    private static SecurityAuditDetails RemovedDetails(RemoveProjectMemberCommand request)
    {
        var details = new SecurityAuditDetails().Add("memberUserId", request.UserId);

        return request.Force ? details.Add("forced", true) : details;
    }
}

/// <summary>
/// Removes <c>UserId</c> from the project. For a ProjectAdmin of the project, a UserAdmin (never their own membership, nor
/// that of an Admin, a super admin or a functional role holder) or an Admin. The last effective ProjectAdmin (active, with a global role of Editor or above) cannot be removed (an Admin
/// may). 409 when the host manages membership, and when the members change concurrently (retry). A membership an identity
/// provider access mapping still gives is a 409 too, unless <c>Force</c>: a live Admin removes it anyway (anyone else
/// sending it: 403), recorded with <c>forced</c>; the user's next call writes it again while their token still carries
/// the mapped role or group.
/// </summary>
public record RemoveProjectMemberCommand(
    int ProjectId,
    [property: ProjectScopeExempt("the member: a user, not a project resource")] int UserId,
    bool Force = false) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        ProjectCheck.OrPermission(ProjectResource.Project(ProjectId), ProjectAction.ManageMembers, BeaconPermissions.UserAdmin)
    ];
}
