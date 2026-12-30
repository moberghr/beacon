using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Mcp;

namespace Beacon.Core.Handlers.Projects.Members;

internal sealed class SetProjectMemberHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IProjectAccessEvaluator projectAccess,
    IProjectMembershipSource membershipSource,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<RoleMappingOptions> roleMapping,
    TimeProvider timeProvider,
    ISecurityAuditRecorder securityAudit,
    ILogger<SetProjectMemberHandler> logger,
    IOptions<McpCallerOptions>? callerOptions = null,
    IMcpCallerGrantsProvider? callerGrants = null)
    : IRequestHandler<SetProjectMemberCommand, SetProjectMemberResult>
{
    public async Task<SetProjectMemberResult> HandleAsync(SetProjectMemberCommand request, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.Role))
        {
            throw new InvalidOperationException("The role must be Viewer, Editor or ProjectAdmin.");
        }

        ProjectMembershipRules.EnsureManagedByBeacon(membershipSource);

        var scope = await projectAccess.GetScopeAsync(cancellationToken);
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await ProjectMembershipRules.RequireMembershipAdministrationAsync(
            context,
            scope,
            await permissionAccessor.GetCurrentAsync(cancellationToken),
            request.ProjectId,
            request.UserId,
            actor,
            logger,
            cancellationToken,
            roleMapping.Value);

        var isActiveUser = await context.Users
            .Where(x => x.Id == request.UserId)
            .Where(x => x.IsEnabled)
            .AnyAsync(cancellationToken);
        if (!isActiveUser)
        {
            throw new BeaconNotFoundException($"User {request.UserId} not found.");
        }

        var mappedUsers = await callerGrants.UsersAsync(callerOptions, cancellationToken);
        var hasRow = await context.ProjectMembers
            .Where(x => x.ProjectId == request.ProjectId)
            .Where(x => x.UserId == request.UserId)
            .AnyAsync(cancellationToken);
        if (hasRow)
        {
            var source = await ExternalAccessHandRules.MemberSourceAsync(context, mappedUsers, request.ProjectId, request.UserId, cancellationToken);
            ExternalAccessHandRules.EnsureMayChangeMemberRole(mappedUsers, source);
        }

        // Upsert as an insert first; a concurrent insert of the same member makes it an update.
        if (!hasRow && await TryAddAsync(context, request, actor, securityAudit, cancellationToken))
        {
            logger.LogInformation(
                ProjectAccessEvents.MemberAdded,
                "Project member added: project {ProjectId}, user {MemberUserId}, role {Role}, by user {ActorId}",
                request.ProjectId,
                request.UserId,
                request.Role,
                actor.LogId);

            return new SetProjectMemberResult(request.ProjectId, request.UserId, request.Role, true);
        }

        // The last-ProjectAdmin condition and the role change run in one serializable transaction.
        var updated = await ProjectMembershipRules.InSerializableTransactionAsync(
            context,
            () => securityAudit.SaveWithEventsAsync(
                context,
                () => context.ProjectMembers
                    .Where(x => x.ProjectId == request.ProjectId)
                    .Where(x => x.UserId == request.UserId)
                    .WhereRoleMayBeChangedByHand(mappedUsers)
                    .WhereChangeKeepsAProjectAdmin(
                        context,
                        request.ProjectId,
                        request.UserId,
                        mayLeaveNoAdmin: request.Role == ProjectRole.ProjectAdmin || scope.IsUnrestricted)
                    .ExecuteUpdateAsync(
                        x => x
                            .SetProperty(y => y.Role, request.Role)
                            // A row changed by hand is a manual row from here on, in the same statement.
                            .SetProperty(y => y.Source, ProjectMemberSource.Manual)
                            .SetProperty(y => y.ModifiedTime, timeProvider.GetUtcNow().UtcDateTime),
                        cancellationToken),
                rows => rows > 0 ? [MemberEvent(SecurityAuditActions.MemberRoleChanged, request)] : [],
                cancellationToken),
            cancellationToken);

        if (updated == 0)
        {
            // The mappings may have written the row since the check above.
            var sourceNow = await ExternalAccessHandRules.MemberSourceAsync(context, mappedUsers, request.ProjectId, request.UserId, cancellationToken);
            ExternalAccessHandRules.EnsureMayChangeMemberRole(mappedUsers, sourceNow);

            throw await RefusedChangeAsync(context, request.ProjectId, request.UserId, cancellationToken);
        }

        logger.LogInformation(
            ProjectAccessEvents.MemberRoleChanged,
            "Project member role set: project {ProjectId}, user {MemberUserId}, role {Role}, by user {ActorId}",
            request.ProjectId,
            request.UserId,
            request.Role,
            actor.LogId);

        return new SetProjectMemberResult(request.ProjectId, request.UserId, request.Role, false);
    }

    private static async Task<bool> TryAddAsync(
        BeaconContext context,
        SetProjectMemberCommand request,
        BeaconActor actor,
        ISecurityAuditRecorder securityAudit,
        CancellationToken cancellationToken)
    {
        await securityAudit.StageAsync(context, MemberEvent(SecurityAuditActions.MemberAdded, request), cancellationToken);
        context.ProjectMembers.Add(new ProjectMember
        {
            ProjectId = request.ProjectId,
            UserId = request.UserId,
            Role = request.Role,
            AddedByUserId = actor.BeaconUserId
        });

        try
        {
            await context.SaveChangesAsync(cancellationToken);

            return true;
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // Neither the member nor its event was written: the role change that follows must not save them again.
            context.ChangeTracker.Clear();

            return false;
        }
    }

    private static SecurityAuditEntry MemberEvent(string action, SetProjectMemberCommand request)
    {
        return new SecurityAuditEntry(action)
            .On(SecurityAuditResources.Project, request.ProjectId)
            .InProject(request.ProjectId)
            .With(new SecurityAuditDetails()
                .Add("memberUserId", request.UserId)
                .Add("role", request.Role));
    }

    // Nothing changed: the row is a ProjectAdmin's and no other effective ProjectAdmin is left, or the row went away
    // concurrently.
    internal static async Task<Exception> RefusedChangeAsync(
        BeaconContext context,
        int projectId,
        int userId,
        CancellationToken cancellationToken)
    {
        var stillMember = await context.ProjectMembers
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.UserId == userId)
            .AnyAsync(cancellationToken);

        return stillMember
            ? new InvalidOperationException("A project keeps at least one active project admin; add another before changing this one.")
            : new BeaconNotFoundException($"User {userId} is not a member of project {projectId}.");
    }
}

/// <summary>
/// Adds <c>UserId</c> to the project with <c>Role</c>, or changes their role. For a ProjectAdmin of the project, a
/// UserAdmin (never their own membership, nor that of an Admin, a super admin or a functional role holder) or an Admin. The last effective ProjectAdmin (active, with a global role of
/// Editor or above) cannot be demoted (an Admin may). 409 when the host manages membership, and when the members change
/// concurrently (retry).
/// </summary>
public record SetProjectMemberCommand(
    int ProjectId,
    [property: ProjectScopeExempt("the member: a user, not a project resource")] int UserId,
    ProjectRole Role) : IRequest<SetProjectMemberResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        ProjectCheck.OrPermission(ProjectResource.Project(ProjectId), ProjectAction.ManageMembers, BeaconPermissions.UserAdmin)
    ];
}

public record SetProjectMemberResult(int ProjectId, int UserId, ProjectRole Role, bool Added);
