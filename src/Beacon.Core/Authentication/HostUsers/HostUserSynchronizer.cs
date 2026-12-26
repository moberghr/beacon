using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.ChangeApprovals;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;

namespace Beacon.Core.Authentication;

/// <summary>
/// Brings the stored user behind a host session to what the host user resolver says: created, its profile, its role rows
/// (<see cref="HostUserRolePlan"/>) and its enabled state. It writes only role rows it marks
/// <see cref="RoleGrantSource.Host"/>, enables only a user it disabled itself (<see cref="BeaconUser.HostDisabledTime"/>),
/// and leaves internal users, archived users, users an identity provider's token created and a super admin's enabled state alone. Each change is one serializable
/// transaction that takes the user's row first, with its security events by the system actor (ids, counts and codes only)
/// and a new security stamp wherever a change by an administrator sets one; a call that changes nothing only reads.
/// </summary>
internal sealed class HostUserSynchronizer(
    IDbContextFactory<BeaconContext> contextFactory,
    IRoleService roleService,
    HostUserResolverRegistration registration,
    BeaconConfiguration configuration,
    IOptions<RoleMappingOptions> roleMapping,
    AdminRoleGrantApproval adminRoleGrants,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    ILogger<HostUserSynchronizer> logger)
{
    public const string AuditSource = "host_resolver";

    /// <summary>The identity provider recorded for the users it creates.</summary>
    public const string IdentityProvider = "host";

    // The Users columns' lengths.
    private const int MaxExternalIdLength = 200;
    private const int MaxDisplayNameLength = 200;

    private const int MaxAttempts = 3;

    public async Task<HostUserSession> SyncAsync(string externalId, BeaconHostUser hostUser, CancellationToken cancellationToken)
    {
        var target = await TargetAsync(externalId, hostUser, cancellationToken);

        return await RetryingAsync(() => SyncOnceAsync(target, cancellationToken));
    }

    /// <summary>The host says this person may not use Beacon: their stored user is disabled, as an administrator would do it.</summary>
    public Task<HostUserSession> DisableAsync(string externalId, CancellationToken cancellationToken)
    {
        return RetryingAsync(() => DisableOnceAsync(externalId, cancellationToken));
    }

    private async Task<HostUserSession> SyncOnceAsync(Target target, CancellationToken cancellationToken)
    {
        // Most calls change nothing: decided from a plain read, and written only from a second one inside the transaction.
        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            var user = await FindAsync(context, target.ExternalId, cancellationToken);
            if (user != null)
            {
                var change = Plan(user, target);
                if (change.Refusal != null)
                {
                    return HostUserSession.Refused(change.Refusal, user.Id);
                }

                if (change.IsEmpty)
                {
                    WarnWithheld(user.Id, change.Roles);

                    return Allowed(user, change.Roles);
                }
            }
        }

        return await InTransactionAsync(
            async context =>
            {
                var user = await FindLockedAsync(context, target.ExternalId, cancellationToken);

                return user == null
                    ? await CreateAsync(context, target, cancellationToken)
                    : await UpdateAsync(context, user, target, cancellationToken);
            },
            cancellationToken);
    }

    private async Task<HostUserSession> DisableOnceAsync(string externalId, CancellationToken cancellationToken)
    {
        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            var user = await FindAsync(context, externalId, cancellationToken);
            if (user == null || !MayDisable(user))
            {
                return HostUserSession.Refused(HostUserRefusals.RefusedByHost, user?.Id);
            }
        }

        return await InTransactionAsync(
            async context =>
            {
                var user = await FindLockedAsync(context, externalId, cancellationToken);
                if (user == null || !MayDisable(user))
                {
                    return new Outcome(HostUserSession.Refused(HostUserRefusals.RefusedByHost, user?.Id));
                }

                var now = timeProvider.GetUtcNow().UtcDateTime;
                user.IsEnabled = false;
                user.HostDisabledTime = now;
                user.SecurityStamp = SecurityStamps.New();
                var superseded = await adminRoleGrants.SupersedePendingAsync(context, user.Id, cancellationToken);
                var revokedKeys = await UserApiKeys.RevokeAllAsync(context, user, now, cancellationToken);
                await StageAsync(context, SecurityAuditActions.UserDisabled, user.Id, Details().Add("apiKeysRevoked", revokedKeys), cancellationToken);
                await context.SaveChangesAsync(cancellationToken);

                return new Outcome(HostUserSession.Refused(HostUserRefusals.RefusedByHost, user.Id), superseded);
            },
            cancellationToken);
    }

    // The resolver says nothing about an internal user, who signs in with a password of Beacon's, or about an identity
    // provider's user, and a super admin is never disabled from outside: all are only refused.
    private static bool MayDisable(BeaconUser user)
    {
        return user.IsEnabled && user.ArchivedTime == null && !user.IsInternalUser && !user.IsSuperAdmin && !BelongsToTokenIssuer(user);
    }

    // A user Beacon provisioned from a token: an MCP caller's (entra:{tenant}, or the OpenID Connect issuer) or a single
    // sign-on user's (the issuer). An equal id does not prove the same person, and the user may hold roles that provider's
    // mappings gave: the host's are never added to them. A name a host chose itself is no issuer, and is taken over.
    private static bool BelongsToTokenIssuer(BeaconUser user)
    {
        return user.IdentityProvider is { } provider
            && (provider.StartsWith("entra:", StringComparison.OrdinalIgnoreCase)
                || provider.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || provider.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
    }

    // Another replica wrote the same user, or an administrator did: again from the plain read, on new contexts. The other
    // replica has usually made the very change, so the next attempt finds nothing to write and takes no lock.
    private static async Task<HostUserSession> RetryingAsync(Func<Task<HostUserSession>> once)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await once();
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsConcurrentChange(ex))
            {
                // Tried again.
            }
        }
    }

    private async Task<HostUserSession> InTransactionAsync(Func<BeaconContext, Task<Outcome>> change, CancellationToken cancellationToken)
    {
        var outcome = await AttemptAsync(change, cancellationToken);
        await adminRoleGrants.NotifySupersededAsync(outcome.Superseded, cancellationToken);

        return outcome.Session;
    }

    private async Task<Outcome> AttemptAsync(Func<BeaconContext, Task<Outcome>> change, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var strategy = context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var outcome = await change(context);
            await transaction.CommitAsync(cancellationToken);

            return outcome;
        });
    }

    private async Task<Outcome> CreateAsync(BeaconContext context, Target target, CancellationToken cancellationToken)
    {
        await DemandFreeUserNameAsync(context, target.UserName, null, cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var roles = RolesFor([], target);
        var user = new BeaconUser
        {
            ExternalId = target.ExternalId,
            IdentityProvider = IdentityProvider,
            UserName = target.UserName,
            Email = target.Email,
            DisplayName = target.DisplayName,
            IsInternalUser = false,
            IsSuperAdmin = false,
            IsEnabled = true,
            UserRoles = roles.ToAdd
                .Select(x =>
                    new BeaconUserRole
                    {
                        RoleId = x.Id,
                        AssignedAt = now,
                        Source = RoleGrantSource.Host
                    })
                .ToList()
        };
        context.Users.Add(user);
        await securityAudit.SaveWithEventsAsync(
            context,
            () =>
            [
                Event(SecurityAuditActions.UserProvisioned, user.Id, Details().Add("roleIds", roles.ToAdd.Select(x => x.Id).ToList()))
            ],
            cancellationToken);
        WarnWithheld(user.Id, roles);

        return new Outcome(new HostUserSession(null, user.Id, roles.ToAdd.Select(x => x.Name).ToList()));
    }

    private async Task<Outcome> UpdateAsync(BeaconContext context, BeaconUser user, Target target, CancellationToken cancellationToken)
    {
        var change = Plan(user, target);
        if (change.Refusal != null)
        {
            return new Outcome(HostUserSession.Refused(change.Refusal, user.Id));
        }

        var session = Allowed(user, change.Roles);
        if (change.IsEmpty)
        {
            return new Outcome(session);
        }

        if (change.UserName)
        {
            await DemandFreeUserNameAsync(context, target.UserName, user.Id, cancellationToken);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        ChangeSubmission? superseded = null;
        if (change.UserName || change.Email || change.Enable)
        {
            // A pending grant of the Admin role was reviewed against how the user signed in: it can no longer be approved.
            superseded = await adminRoleGrants.SupersedePendingAsync(context, user.Id, cancellationToken);
        }

        if (change.Enable)
        {
            // Re-enabling restores no key either: one that is still active is revoked.
            user.IsEnabled = true;
            user.HostDisabledTime = null;
            var revokedKeys = await UserApiKeys.RevokeAllAsync(context, user, now, cancellationToken);
            await StageAsync(context, SecurityAuditActions.UserEnabled, user.Id, Details().Add("apiKeysRevoked", revokedKeys), cancellationToken);
        }

        if (change.UserName || change.Email || change.DisplayName)
        {
            user.UserName = target.UserName;
            user.Email = target.Email;
            user.DisplayName = target.DisplayName;
            await StageAsync(
                context,
                SecurityAuditActions.UserUpdated,
                user.Id,
                Details()
                    .Add("userNameChanged", change.UserName)
                    .Add("emailChanged", change.Email)
                    .Add("displayNameChanged", change.DisplayName)
                    .Add("sessionsSignedOut", change.EndsSessions),
                cancellationToken);
        }

        if (change.Roles.ChangesRoles)
        {
            await ApplyRolesAsync(context, user, change.Roles, now, cancellationToken);
        }

        if (change.EndsSessions)
        {
            user.SecurityStamp = SecurityStamps.New();
        }

        await context.SaveChangesAsync(cancellationToken);
        WarnWithheld(user.Id, change.Roles);

        return new Outcome(session, superseded);
    }

    private async Task ApplyRolesAsync(BeaconContext context, BeaconUser user, HostUserRolePlan roles, DateTime now, CancellationToken cancellationToken)
    {
        var removedIds = roles.ToRemove
            .Select(x => x.Id)
            .ToList();
        var levelBefore = user.UserRoles
            .Select(x => x.Role.Level)
            .DefaultIfEmpty(0)
            .Max();
        var levelAfter = user.UserRoles
            .Where(x => !removedIds.Contains(x.RoleId))
            .Select(x => x.Role.Level)
            .Concat(roles.ToAdd.Select(x => x.Level))
            .DefaultIfEmpty(0)
            .Max();
        var details = Details()
            .Add("addedRoleIds", roles.ToAdd.Select(x => x.Id).ToList())
            .Add("removedRoleIds", removedIds);

        if (levelBefore >= RoleService.RoleLevels.Editor && levelAfter < RoleService.RoleLevels.Editor)
        {
            var orphaned = await ExternalAccessReconciler.ProjectsLeftWithoutAdmin(context, user.Id).ToListAsync(cancellationToken);
            if (orphaned.Count > 0)
            {
                // Not held back: the host took the role away, and an Admin can still manage the project.
                logger.LogWarning(
                    "The host user resolver removed the Editor role of user {UserId}, the only effective project admin of project(s) {ProjectIds}.",
                    user.Id,
                    string.Join(",", orphaned));
                details.Add("projectsWithoutAdmin", orphaned.Count);
            }
        }

        foreach (var row in user.UserRoles.Where(x => removedIds.Contains(x.RoleId)).ToList())
        {
            context.UserRoles.Remove(row);
        }

        foreach (var role in roles.ToAdd)
        {
            context.UserRoles.Add(new BeaconUserRole
            {
                UserId = user.Id,
                RoleId = role.Id,
                AssignedAt = now,
                Source = RoleGrantSource.Host
            });
        }

        await StageAsync(context, SecurityAuditActions.RolesChanged, user.Id, details, cancellationToken);
    }

    // Archived rows are read too: the external id is unique over them, and an archived user is never created again.
    internal static IQueryable<BeaconUser> ByExternalId(BeaconContext context, string externalId)
    {
        return context.Users
            .IgnoreQueryFilters()
            .Where(x => x.ExternalId == externalId);
    }

    private static async Task<BeaconUser?> FindAsync(BeaconContext context, string externalId, CancellationToken cancellationToken)
    {
        var user = await ByExternalId(context, externalId)
            .Include(x => x.UserRoles)
            .ThenInclude(x => x.Role)
            .FirstOrDefaultAsync(cancellationToken);

        // A database whose collation ignores case may answer with another person's row.
        if (user != null && !string.Equals(user.ExternalId, externalId, StringComparison.Ordinal))
        {
            throw new HostUserResolutionException("external_id_differs_by_case");
        }

        return user;
    }

    // The user's row first, as a role change by an administrator takes it: the two run one after the other. An archived user
    // has no row to take and is refused by the plan.
    private static async Task<BeaconUser?> FindLockedAsync(BeaconContext context, string externalId, CancellationToken cancellationToken)
    {
        var id = await ByExternalId(context, externalId)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (id == null)
        {
            return null;
        }

        await AdminRoleGrantApproval.LockUserAsync(context, id.Value, cancellationToken);

        return await FindAsync(context, externalId, cancellationToken);
    }

    // A clear reason for the log; the unique index still decides between two concurrent writers.
    private static async Task DemandFreeUserNameAsync(BeaconContext context, string userName, int? userId, CancellationToken cancellationToken)
    {
        var taken = await context.Users
            .Where(x => x.UserName == userName)
            .Where(x => userId == null || x.Id != userId)
            .AnyAsync(cancellationToken);
        if (taken)
        {
            throw new HostUserResolutionException("user_name_taken");
        }
    }

    // What the resolver answered, checked before anything is written, with the stored roles (seeded first on a new database:
    // a host that owns sign-in has no first-run setup to do it).
    private async Task<Target> TargetAsync(string externalId, BeaconHostUser hostUser, CancellationToken cancellationToken)
    {
        if (!string.Equals(hostUser.ExternalId, externalId, StringComparison.Ordinal))
        {
            throw new HostUserResolutionException("external_id_is_not_the_sessions_name_identifier");
        }

        var userName = UserAccountFields.Trimmed(hostUser.UserName);
        var email = UserAccountFields.TrimmedEmail(hostUser.Email);
        var displayName = string.IsNullOrWhiteSpace(hostUser.DisplayName) ? userName : hostUser.DisplayName.Trim();
        var invalid = externalId.Length > MaxExternalIdLength ? "external_id_too_long"
            : userName.Length is 0 or > UserAccountFields.MaxUserNameLength || userName.Any(char.IsControl) ? "invalid_user_name"
            : email?.Length > UserAccountFields.MaxEmailLength || email?.Any(char.IsControl) == true ? "invalid_email"
            : displayName.Length > MaxDisplayNameLength || displayName.Any(char.IsControl) ? "invalid_display_name"
            : hostUser.Roles == null ? "no_role_list"
            : null;
        if (invalid != null)
        {
            throw new HostUserResolutionException(invalid);
        }

        var roles = await StoredRolesAsync(cancellationToken);
        if (HostUserRolePlan.NeedsSeeding(hostUser.Roles!, roles, roleMapping.Value))
        {
            try
            {
                await roleService.SeedSystemRolesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
            {
                // Seeded concurrently; the roles are read below.
            }

            roles = await StoredRolesAsync(cancellationToken);
        }

        return new Target(externalId, userName, email, displayName, hostUser.Roles!, roles);
    }

    private async Task<List<HostRole>> StoredRolesAsync(CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.Roles
            .Select(x =>
                new HostRole(x.Id, x.Name, x.IsSystemRole, x.Level))
            .ToListAsync(cancellationToken);
    }

    private Change Plan(BeaconUser user, Target target)
    {
        var refusal = user.ArchivedTime != null ? HostUserRefusals.Archived
            : user.IsInternalUser ? HostUserRefusals.InternalUser
            : BelongsToTokenIssuer(user) ? HostUserRefusals.OtherIdentityProvider
            : !user.IsEnabled && user.HostDisabledTime == null ? HostUserRefusals.DisabledInBeacon
            : null;
        var held = user.UserRoles
            .Select(x => new HeldHostRole(new HostRole(x.RoleId, x.Role.Name, x.Role.IsSystemRole, x.Role.Level), x.Source))
            .ToList();

        return new Change(
            refusal,
            Enable: !user.IsEnabled,
            UserName: !string.Equals(user.UserName, target.UserName, StringComparison.Ordinal),
            Email: !string.Equals(user.Email ?? string.Empty, target.Email ?? string.Empty, StringComparison.Ordinal),
            DisplayName: !string.Equals(user.DisplayName, target.DisplayName, StringComparison.Ordinal),
            RolesFor(held, target));
    }

    private HostUserRolePlan RolesFor(IReadOnlyList<HeldHostRole> held, Target target)
    {
        return HostUserRolePlan.Compute(
            target.RoleNames,
            target.StoredRoles,
            held,
            registration.Options,
            roleMapping.Value,
            configuration.ApprovalWorkflow.Covers(ChangeApprovalKind.AdminRoleGrant));
    }

    private static HostUserSession Allowed(BeaconUser user, HostUserRolePlan roles)
    {
        var names = user.UserRoles
            .Where(x => roles.ToRemove.All(y => y.Id != x.RoleId))
            .Select(x => x.Role.Name)
            .Concat(roles.ToAdd.Select(x => x.Name))
            .ToList();

        return new HostUserSession(null, user.Id, names);
    }

    private void WarnWithheld(int userId, HostUserRolePlan roles)
    {
        if (roles.Withheld > 0 && registration.WithheldRolesWarned.TryAdd(userId, 0))
        {
            logger.LogWarning(
                "{RoleCount} role(s) the host user resolver named for user {UserId} were not given: an unknown name, the Admin role or a functional role the resolver may not give (AllowAdminRole, AllowFunctionalRoles), an Admin grant the approval workflow reviews, or functional roles separation of duties keeps apart",
                roles.Withheld,
                userId);
        }
    }

    private Task StageAsync(BeaconContext context, string action, int userId, SecurityAuditDetails details, CancellationToken cancellationToken)
    {
        return securityAudit.StageAsync(context, Event(action, userId, details), cancellationToken);
    }

    private static SecurityAuditEntry Event(string action, int userId, SecurityAuditDetails details)
    {
        return new SecurityAuditEntry(action)
            .By(SecurityAuditActor.System)
            .On(SecurityAuditResources.User, userId)
            .With(details);
    }

    private static SecurityAuditDetails Details()
    {
        return new SecurityAuditDetails().AddCode("source", AuditSource);
    }

    private static bool IsConcurrentChange(Exception ex)
    {
        return ex is BeaconConflictException
            || DbSerializationConflict.IsSerializationConflict(ex)
            || (ex is DbUpdateException update && DbUniqueViolation.IsUniqueViolation(update));
    }

    private sealed record Target(
        string ExternalId,
        string UserName,
        string? Email,
        string DisplayName,
        IReadOnlyCollection<string> RoleNames,
        IReadOnlyList<HostRole> StoredRoles);

    private sealed record Change(string? Refusal, bool Enable, bool UserName, bool Email, bool DisplayName, HostUserRolePlan Roles)
    {
        /// <summary>What ends every session of the user when an administrator does it.</summary>
        public bool EndsSessions => Enable || UserName || Email || Roles.ChangesRoles;

        public bool IsEmpty => !EndsSessions && !DisplayName;
    }

    private sealed record Outcome(HostUserSession Session, ChangeSubmission? Superseded = null);
}
