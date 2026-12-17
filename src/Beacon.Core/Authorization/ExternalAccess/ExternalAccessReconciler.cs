using System.Collections.Concurrent;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.ChangeApprovals;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Core.Mcp;

namespace Beacon.Core.Authorization.ExternalAccess;

/// <summary>
/// Brings a user's global role rows and project member rows to what the identity-provider access mappings
/// (<c>Beacon:Mcp:Callers:Users:AccessMappings</c>) give the token's app roles and groups. It changes only rows it
/// created (<see cref="ExternalAccessPlan"/>); everything is written in one transaction with its security events.
/// </summary>
public interface IExternalAccessReconciler
{
    /// <summary>False where Beacon does not manage project membership: only the global role is reconciled.</summary>
    bool ManagesMembership { get; }

    /// <param name="groupsKnown">False for a token without a groups claim (group overage): nothing is removed or lowered.</param>
    /// <param name="tokenIssuedAt">The token's <c>iat</c>. Null, or older than the last reconciled token's, changes nothing.</param>
    Task<ExternalAccessResult> ReconcileAsync(
        int userId,
        IReadOnlySet<string> roles,
        IReadOnlySet<string> groups,
        bool groupsKnown,
        DateTimeOffset? tokenIssuedAt,
        CancellationToken cancellationToken);
}

/// <summary>What a reconciliation did.</summary>
public enum ExternalAccessResult
{
    /// <summary>The mode is off, or the user is missing, disabled or archived.</summary>
    NotApplicable = 0,

    /// <summary>The user's rows are what the token gives, changed or not.</summary>
    Reconciled = 1,

    /// <summary>The token is older than the last one reconciled, or carries no issue time: nothing changed.</summary>
    OlderToken = 2
}

internal sealed class ExternalAccessReconciler(
    IDbContextFactory<BeaconContext> contextFactory,
    IOptions<McpCallerOptions> options,
    IProjectMembershipSource membershipSource,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    ILogger<ExternalAccessReconciler> logger,
    IMcpCallerGrantsProvider? grantsProvider = null) : IExternalAccessReconciler
{
    public const string AuditSource = "idp_mapping";

    // The mapped project ids the missing-project warning already named in this process: the mappings are configuration,
    // so it would otherwise repeat on every reconciliation of every mapped user.
    private static readonly ConcurrentDictionary<int, byte> MissingProjectsWarned = new();

    public bool ManagesMembership => ProjectMembershipRules.IsManagedByBeacon(membershipSource);

    public async Task<ExternalAccessResult> ReconcileAsync(
        int userId,
        IReadOnlySet<string> roles,
        IReadOnlySet<string> groups,
        bool groupsKnown,
        DateTimeOffset? tokenIssuedAt,
        CancellationToken cancellationToken)
    {
        // The mappings in force: the configured ones plus those stored in Beacon.
        var users = grantsProvider == null
            ? options.Value.Users
            : await grantsProvider.GetEffectiveUsersAsync(cancellationToken);
        if (users.ManageMembership == McpMembershipManagement.Off)
        {
            return ExternalAccessResult.NotApplicable;
        }

        if (tokenIssuedAt == null)
        {
            return ExternalAccessResult.OlderToken;
        }

        // A stored mapping Beacon cannot read is not a removed one: while one is unreadable nothing is taken away.
        var mappingsComplete = grantsProvider == null
            || (await grantsProvider.GetStoredAsync(cancellationToken)).UnreadableEntries == 0;
        var matchedKeys = ExternalAccessMappings.MatchedKeys(users, roles, groups);
        var request = new Request(
            userId,
            // Without a groups claim the token cannot show that a group was left: add what its app roles give, remove nothing.
            groupsKnown && mappingsComplete ? users.ManageMembership : McpMembershipManagement.Additive,
            ExternalAccessMappings.GrantOf(users, matchedKeys),
            matchedKeys.Count,
            tokenIssuedAt.Value.UtcDateTime);

        try
        {
            return await AttemptAsync(request, cancellationToken);
        }
        catch (Exception ex) when (IsConcurrentChange(ex))
        {
            // A concurrent call for the same user or a concurrent hand edit: once more from the start, on a new
            // context, so nothing tracked or staged in the failed attempt is saved again.
            return await AttemptAsync(request, cancellationToken);
        }
    }

    private async Task<ExternalAccessResult> AttemptAsync(Request request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var strategy = context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var result = await ApplyAsync(context, request, cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return result;
        });
    }

    private async Task<ExternalAccessResult> ApplyAsync(BeaconContext context, Request request, CancellationToken cancellationToken)
    {
        // The user's row first, as a role change by an administrator takes it: the two run one after the other.
        if (await AdminRoleGrantApproval.LockUserAsync(context, request.UserId, cancellationToken) == 0)
        {
            return ExternalAccessResult.NotApplicable;
        }

        var user = await context.Users
            .Where(x => x.Id == request.UserId)
            .FirstOrDefaultAsync(cancellationToken);
        if (user == null || !user.IsEnabled)
        {
            return ExternalAccessResult.NotApplicable;
        }

        if (user.ExternalAccessTokenIssuedAt != null && request.TokenIssuedAt < user.ExternalAccessTokenIssuedAt)
        {
            return ExternalAccessResult.OlderToken;
        }

        var roleRows = await context.UserRoles
            .Where(x => x.UserId == request.UserId)
            .Include(x => x.Role)
            .ToListAsync(cancellationToken);
        var roles = roleRows
            .Select(x => new ExternalAccessRoleRow(x.RoleId, x.Role.Name, x.Role.Level, x.Source))
            .ToList();

        var reconcileMembers = ManagesMembership;
        var memberRows = reconcileMembers
            ? await context.ProjectMembers
                .Where(x => x.UserId == request.UserId)
                .ToListAsync(cancellationToken)
            : [];
        var mappedProjectIds = request.Grant.Projects.Keys.ToList();
        var liveProjectIds = reconcileMembers && mappedProjectIds.Count > 0
            ? await context.Projects
                .Where(x => mappedProjectIds.Contains(x.Id))
                .Select(x => x.Id)
                .ToListAsync(cancellationToken)
            : [];

        var plan = ExternalAccessPlan.Compute(
            request.Mode,
            request.Grant,
            user.IsSuperAdmin || roles.Any(x => x.Level >= RoleService.RoleLevels.Admin),
            roles,
            memberRows.Select(x => new ExternalAccessMemberRow(x.ProjectId, x.Role, x.Source)).ToList(),
            reconcileMembers,
            liveProjectIds.ToHashSet());

        var newlyMissingProjectIds = new List<int>();
        foreach (var projectId in plan.SkippedProjectIds)
        {
            if (MissingProjectsWarned.TryAdd(projectId, 0))
            {
                newlyMissingProjectIds.Add(projectId);
            }
        }

        if (newlyMissingProjectIds.Count > 0)
        {
            logger.LogWarning(
                "Access mappings name project(s) {ProjectIds} that do not exist: no membership written for user {UserId}.",
                string.Join(",", newlyMissingProjectIds),
                request.UserId);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var events = new List<SecurityAuditEntry>();
        if (plan.ChangesRoles)
        {
            events.Add(await ApplyRolesAsync(context, user, roleRows, roles, plan, request, now, cancellationToken));
        }

        events.AddRange(ApplyMembers(context, memberRows, plan, request, now));

        user.ExternalAccessTokenIssuedAt = request.TokenIssuedAt;
        foreach (var entry in events)
        {
            await securityAudit.StageAsync(context, entry, cancellationToken);
        }

        await context.SaveChangesAsync(cancellationToken);

        if (!plan.IsEmpty)
        {
            logger.LogInformation(
                "Access mappings applied to user {UserId}: role added {RoleAdded}, roles removed {RolesRemoved}, members added {MembersAdded}, changed {MembersChanged}, removed {MembersRemoved}.",
                request.UserId,
                plan.RoleToAdd != null,
                plan.RolesToRemove.Count,
                plan.MembersToAdd.Count,
                plan.MembersToChange.Count,
                plan.MembersToRemove.Count);
        }

        return ExternalAccessResult.Reconciled;
    }

    // The role rows removed and added, a new security stamp (a role change signs out the user's sessions, as one by an
    // administrator does) and the one event. The stamp is set here, in this save: the sign-out-everywhere path would
    // also refuse the token this change came from.
    private async Task<SecurityAuditEntry> ApplyRolesAsync(
        BeaconContext context,
        BeaconUser user,
        List<BeaconUserRole> roleRows,
        List<ExternalAccessRoleRow> roles,
        ExternalAccessPlan plan,
        Request request,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var removedRoleIds = plan.RolesToRemove
            .Select(x => x.RoleId)
            .ToList();
        foreach (var row in roleRows.Where(x => removedRoleIds.Contains(x.RoleId)))
        {
            context.UserRoles.Remove(row);
        }

        var addedRoleIds = new List<int>();
        if (plan.RoleToAdd != null)
        {
            var roleId = await context.Roles
                .Where(x => x.Name == plan.RoleToAdd)
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException($"Role '{plan.RoleToAdd}' does not exist.");
            addedRoleIds.Add(roleId);
            context.UserRoles.Add(new BeaconUserRole
            {
                UserId = user.Id,
                RoleId = roleId,
                AssignedAt = now,
                Source = RoleGrantSource.IdentityProvider
            });
        }

        user.SecurityStamp = SecurityStamps.New();

        var details = Details(request)
            .Add("addedRoleIds", addedRoleIds)
            .Add("removedRoleIds", removedRoleIds);
        if (plan.LevelAfter(roles) < RoleService.RoleLevels.Editor && roles.Any(x => x.Level >= RoleService.RoleLevels.Editor))
        {
            var orphaned = await ProjectsLeftWithoutAdmin(context, user.Id).ToListAsync(cancellationToken);
            if (orphaned.Count > 0)
            {
                // Not held back: the identity provider took the role away, and an Admin can still manage the project.
                logger.LogWarning(
                    "Access mappings removed the Editor role of user {UserId}, the only effective project admin of project(s) {ProjectIds}.",
                    user.Id,
                    string.Join(",", orphaned));
                details.Add("projectsWithoutAdmin", orphaned.Count);
            }
        }

        return new SecurityAuditEntry(SecurityAuditActions.RolesChanged)
            .By(SecurityAuditActor.System)
            .On(SecurityAuditResources.User, user.Id)
            .With(details);
    }

    private static List<SecurityAuditEntry> ApplyMembers(
        BeaconContext context,
        List<ProjectMember> memberRows,
        ExternalAccessPlan plan,
        Request request,
        DateTime now)
    {
        var events = new List<SecurityAuditEntry>();

        foreach (var removal in plan.MembersToRemove)
        {
            context.ProjectMembers.Remove(memberRows.First(x => x.ProjectId == removal.ProjectId));
            events.Add(MemberEvent(SecurityAuditActions.MemberRemoved, removal.ProjectId, request, Details(request)));
        }

        foreach (var change in plan.MembersToChange)
        {
            var row = memberRows.First(x => x.ProjectId == change.ProjectId);
            row.Role = change.To;
            row.ModifiedTime = now;
            events.Add(MemberEvent(SecurityAuditActions.MemberRoleChanged, change.ProjectId, request, Details(request).Add("role", change.To)));
        }

        foreach (var addition in plan.MembersToAdd)
        {
            context.ProjectMembers.Add(new ProjectMember
            {
                ProjectId = addition.ProjectId,
                UserId = request.UserId,
                Role = addition.To,
                Source = ProjectMemberSource.IdentityProvider
            });
            events.Add(MemberEvent(SecurityAuditActions.MemberAdded, addition.ProjectId, request, Details(request).Add("role", addition.To)));
        }

        return events;
    }

    // The projects where the user holds ProjectAdmin and nobody else is an effective one (enabled, not archived, with a
    // global role of Editor or above), as ProjectMembershipRules.WhereChangeKeepsAProjectAdmin counts them.
    internal static IQueryable<int> ProjectsLeftWithoutAdmin(BeaconContext context, int userId)
    {
        return context.ProjectMembers
            .Where(x => x.UserId == userId)
            .Where(x => x.Role == ProjectRole.ProjectAdmin)
            .Where(x => !context.ProjectMembers
                .Where(y => y.ProjectId == x.ProjectId)
                .Where(y => y.UserId != userId)
                .Where(y => y.Role == ProjectRole.ProjectAdmin)
                .Where(y => y.User.IsEnabled)
                .Where(y => y.User.ArchivedTime == null)
                .Any(y => y.User.IsSuperAdmin || y.User.UserRoles.Any(z => z.Role.Level >= RoleService.RoleLevels.Editor)))
            .Select(x => x.ProjectId)
            .OrderBy(x => x);
    }

    private static SecurityAuditEntry MemberEvent(string action, int projectId, Request request, SecurityAuditDetails details)
    {
        return new SecurityAuditEntry(action)
            .By(SecurityAuditActor.System)
            .On(SecurityAuditResources.Project, projectId)
            .InProject(projectId)
            .With(details.Add("memberUserId", request.UserId));
    }

    private static SecurityAuditDetails Details(Request request)
    {
        return new SecurityAuditDetails()
            .AddCode("source", AuditSource)
            .Add("matchedMappings", request.MatchedMappings);
    }

    private static bool IsConcurrentChange(Exception ex)
    {
        return ex is BeaconConflictException
            || DbSerializationConflict.IsSerializationConflict(ex)
            || (ex is DbUpdateException update && DbUniqueViolation.IsUniqueViolation(update));
    }

    private sealed record Request(
        int UserId,
        McpMembershipManagement Mode,
        ExternalAccessGrant Grant,
        int MatchedMappings,
        DateTime TokenIssuedAt);
}
