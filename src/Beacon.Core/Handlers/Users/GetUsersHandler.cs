using Beacon.Core.Data;
using Beacon.Core.Helpers;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Mcp;

namespace Beacon.Core.Handlers.Users;

internal sealed class GetUsersHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<McpCallerOptions>? callerOptions = null,
    IMcpCallerGrantsProvider? callerGrants = null,
    HostUserResolverRegistration? hostResolver = null)
    : IRequestHandler<GetUsersQuery, PagedList<UserEntry>>
{
    public async Task<PagedList<UserEntry>> HandleAsync(GetUsersQuery request, CancellationToken cancellationToken)
    {
        // Only an Admin now (live roles) removes a role a mapping still gives anyway.
        var mayForce = (await permissionAccessor.GetCurrentAsync(cancellationToken)).IsAdmin;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var query = context.Users.AsQueryable();

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            query = query.Where(x =>
                x.UserName.Contains(request.Search) ||
                (x.Email != null && x.Email.Contains(request.Search)) ||
                (x.DisplayName != null && x.DisplayName.Contains(request.Search)));
        }

        var mappedUsers = await callerGrants.UsersAsync(callerOptions, cancellationToken);
        var protectedRoles = ExternalAccessHandRules.ProtectedGlobalRoles(mappedUsers);
        var keepsHostRoles = hostResolver != null;

        return await query
            .Select(x =>
                new UserEntry
                {
                    Id = x.Id,
                    UserName = x.UserName,
                    Email = x.Email,
                    DisplayName = x.DisplayName,
                    IsInternalUser = x.IsInternalUser,
                    IsSuperAdmin = x.IsSuperAdmin,
                    IsEnabled = x.IsEnabled,
                    LastLoginAt = x.LastLoginAt,
                    Roles = x.UserRoles
                        .Select(y => new UserRoleEntry(
                            y.Role.Id,
                            y.Role.Name,
                            y.Role.Level,
                            y.Source == RoleGrantSource.IdentityProvider,
                            (y.Source != RoleGrantSource.IdentityProvider || !protectedRoles.Contains(y.Role.Name))
                                && (y.Source != RoleGrantSource.Host || !keepsHostRoles),
                            mayForce
                                && ((y.Source == RoleGrantSource.IdentityProvider && protectedRoles.Contains(y.Role.Name))
                                    || (y.Source == RoleGrantSource.Host && keepsHostRoles)),
                            y.Source == RoleGrantSource.Host))
                        .ToList(),
                })
            .ToPagedListAsync(request, cancellationToken, defaultSort: "userName");
    }
}

/// <summary>Alphabetical by user name unless <c>sort</c> says otherwise; <c>search</c> matches name, e-mail and display name.</summary>
[ProjectScopeExempt("user management, gated by the UserAdmin permission; no project data", Policy = BeaconPermissions.UserAdminPolicy)]
public record GetUsersQuery : ListRequest, IRequest<PagedList<UserEntry>>
{
    public string? Search { get; init; }
}

public record UserEntry
{
    public int Id { get; init; }

    public string UserName { get; init; } = string.Empty;

    public string? Email { get; init; }

    public string? DisplayName { get; init; }

    public bool IsInternalUser { get; init; }

    public bool IsSuperAdmin { get; init; }

    public bool IsEnabled { get; init; }

    public DateTime? LastLoginAt { get; init; }

    public List<UserRoleEntry> Roles { get; init; } = [];
}

/// <summary>
/// A role the user holds. <c>FromIdentityProvider</c>: an identity provider access mapping gave it. <c>CanRemove</c> is
/// false while such a mapping still names the role (a removal by hand would be granted again). <c>CanForceRemove</c> is
/// true only for such a role and a caller who is an Admin now: it may be removed anyway
/// (<see cref="SetUserRolesCommand.Force"/>), and the user's next call may grant it again.
/// <c>FromHost</c>: the host user resolver gave it; while the host has a resolver, the two flags read the same way.
/// </summary>
public record UserRoleEntry(
    int Id,
    string Name,
    int Level,
    bool FromIdentityProvider = false,
    bool CanRemove = true,
    bool CanForceRemove = false,
    bool FromHost = false);
