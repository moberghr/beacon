using Beacon.Core.Models.UserManagement;
using Beacon.Core.Services;
using Warp.Core.Handlers;
using Beacon.Core.Authorization;

namespace Beacon.Core.Handlers.Users;

internal sealed class CreateExternalUserHandler(
    IUserManagementService userService,
    UserAdministrationRules rules,
    IBeaconActorAccessor actorAccessor)
    : IRequestHandler<CreateExternalUserCommand, Unit>
{
    public async Task<Unit> HandleAsync(CreateExternalUserCommand request, CancellationToken cancellationToken)
    {
        // Stored, and looked up to log the creation, trimmed.
        request = request with { UserName = UserAccountFields.Trimmed(request.UserName), Email = UserAccountFields.TrimmedEmail(request.Email) };

        // The roles are checked before the user is created: a refused role creates nobody.
        var roles = await rules.RolesAsync(request.RoleIds, cancellationToken);
        await rules.DemandMayAssignAsync(null, roles, roles, cancellationToken);

        // Recorded on every role assignment as who assigned it.
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        var serviceRequest = new CreateExternalUserRequest
        {
            ExternalId = request.ExternalId,
            UserName = request.UserName,
            Email = request.Email,
            DisplayName = request.DisplayName,
            RoleIds = request.RoleIds.ToList(),
            AssignedByUserId = actor.UserId,
        };

        var response = await userService.CreateExternalUserAsync(serviceRequest, cancellationToken);

        if (!response.Success)
        {
            throw new InvalidOperationException(response.Message ?? "Failed to create user.");
        }

        await rules.LogCreatedAsync(request.UserName, false, cancellationToken);

        return Unit.Value;
    }
}

/// <summary>
/// Creates an external user with <c>RoleIds</c>, who signs in through the identity provider as the subject <c>ExternalId</c>.
/// For an Admin or a UserAdmin; only an Admin assigns the Admin role or a functional role (403), and separation of duties,
/// when on, refuses a conflicting pair (400). The new user and the roles assigned are logged. While the approval workflow
/// reviews grants of the Admin role, the user is created with the other roles and the Admin role waits for another live
/// Admin's approval.
/// </summary>
[ProjectScopeExempt("user management, gated by the UserAdmin permission; no project data", Policy = BeaconPermissions.UserAdminPolicy)]
public record CreateExternalUserCommand(
    string ExternalId,
    string UserName,
    string? Email,
    string? DisplayName,
    int[] RoleIds) : IRequest<Unit>;
