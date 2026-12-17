using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Helpers;
using Beacon.Core.Models;
using Beacon.Core.Services;

namespace Beacon.Core.Mcp;

/// <summary>
/// Default <see cref="IMcpCallerMapper"/>, driven by <c>Beacon:Mcp:Callers</c> (<see cref="McpCallerOptions"/>).
/// Expects raw Entra claim names. Before any matching, the token must come from one of
/// <see cref="McpCallerOptions.AllowedTenants"/> (<c>tid</c>), carry one of the bearer audiences Beacon validates
/// (<c>aud</c>, re-checked here as defense in depth), and classify as a delegated or an app-only access token (see
/// <see cref="ClassifyToken"/>) — ID tokens and unclassifiable tokens are rejected. Resolution order:
/// <list type="number">
/// <item>A configured system whose <c>ObjectId</c> equals <c>oid</c> (service user or service principal, any token type).</item>
/// <item>A configured system whose <c>ClientId</c> equals <c>azp</c>/<c>appid</c>, for app-only tokens only. A delegated
/// user token also carries the calling app's <c>azp</c>, so matching it there would turn every user into that system.</item>
/// <item>User mode, for delegated tokens, when enabled and the role/group requirement holds.</item>
/// </list>
/// A user caller's host claims are those <see cref="McpUserCallerOptions.HostClaimMappings"/> lists for the app roles
/// and groups its token holds; nothing else of the token becomes a host claim.
/// While <see cref="McpUserCallerOptions.ManageMembership"/> is on, the user's stored global role and project member
/// rows are brought to what <see cref="McpUserCallerOptions.AccessMappings"/> give the token before the caller is
/// returned (<see cref="IExternalAccessReconciler"/>); a reconciliation that fails refuses the call.
/// Anything else is unknown and gets <c>null</c> (no access). The projects a caller is mapped to are its configured
/// ones; what it reaches in them is decided per request by the project access evaluator: a system caller its
/// configured projects, a user caller its configured projects within its Beacon user's access (a restricted project
/// only as a member; a disabled or archived user nothing), a user caller without a Beacon user its configured open
/// projects.
/// </summary>
public sealed class ConfiguredMcpCallerMapper(
    IOptions<McpCallerOptions> options,
    IMemoryCache cache,
    McpCallerSubjectHasher subjectHasher,
    ILogger<ConfiguredMcpCallerMapper> logger,
    IUserManagementService? registeredUserManagementService = null,
    JwtAuthenticationOptions? jwtOptions = null,
    IExternalAccessReconciler? accessReconciler = null,
    McpAccessReconcileGate? accessGate = null) : IMcpCallerMapper
{
    private readonly IUserManagementService? userManagementService = registeredUserManagementService.OrNull();

    // Short on purpose: within this window a disabled Beacon user's caller is still mapped (not provisioned again), but
    // project access reads the user's live state on every request, so from its next call it reaches no project.
    private static readonly TimeSpan ProvisionedUserCacheDuration = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan GroupOverageNoteInterval = TimeSpan.FromHours(1);

    // How long an unchanged caller (same user, same matched mapping keys, same configuration) is not reconciled again.
    // Rows changed outside the reconciler are brought back in line within this time; a changed token reconciles at once.
    internal static readonly TimeSpan AccessFingerprintDuration = TimeSpan.FromMinutes(5);

    public async Task<McpCaller?> MapAsync(ClaimsPrincipal jwtPrincipal, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var tenantId = GetClaim(jwtPrincipal, "tid");
        if (tenantId == null || !settings.AllowedTenants.Contains(tenantId, StringComparer.OrdinalIgnoreCase))
        {
            logger.LogInformation("MCP caller rejected: token tenant is missing or not in Beacon:Mcp:Callers:AllowedTenants.");
            return null;
        }

        if (!HasAllowedAudience(jwtPrincipal))
        {
            logger.LogInformation("MCP caller rejected: token audience is not one of Beacon's configured bearer audiences.");
            return null;
        }

        var objectId = GetClaim(jwtPrincipal, "oid");
        var clientId = GetClaim(jwtPrincipal, "azp") ?? GetClaim(jwtPrincipal, "appid");
        var subject = objectId ?? clientId ?? GetClaim(jwtPrincipal, "sub");
        if (string.IsNullOrEmpty(subject))
        {
            logger.LogDebug("MCP caller rejected: token has no oid, azp/appid or sub claim.");
            return null;
        }

        var subjectHash = subjectHasher.Hash(tenantId, subject);
        var tokenKind = ClassifyToken(jwtPrincipal);
        if (tokenKind == McpTokenKind.Unrecognized)
        {
            logger.LogInformation("MCP caller {CallerHash} rejected: not a delegated or app-only access token (ID token or unclassifiable).", subjectHash);
            return null;
        }

        var isAppOnly = tokenKind == McpTokenKind.AppOnly;

        var system = FindSystem(settings.Systems, objectId, clientId, isAppOnly);
        if (system != null)
        {
            return new McpCaller(
                McpCallerKind.System,
                system.Name,
                subjectHash,
                BeaconUserId: null,
                system.ProjectIds.Distinct().ToList(),
                system.Scope,
                system.HostClaims
                    .Select(x => new Claim(x.Type, x.Value))
                    .ToList());
        }

        if (isAppOnly || !settings.Users.Enabled || string.IsNullOrEmpty(objectId))
        {
            logger.LogInformation("MCP caller {CallerHash} rejected: not a configured system and not an accepted user.", subjectHash);
            return null;
        }

        var roles = GetClaimValues(jwtPrincipal, "roles");
        var groups = GetClaimValues(jwtPrincipal, "groups");
        if (!IsUserAdmitted(settings.Users, roles, groups))
        {
            logger.LogInformation("MCP caller {CallerHash} rejected: user lacks the required role or group.", subjectHash);
            return null;
        }

        ProvisionedUser? beaconUser = null;
        if (settings.Users.AutoProvision)
        {
            var provisioning = await ProvisionUserAsync(jwtPrincipal, tenantId, objectId, subjectHash, settings.Users, cancellationToken);
            if (!provisioning.Accepted)
            {
                return null;
            }

            beaconUser = provisioning.User;
        }

        NoteGroupOverage(jwtPrincipal, settings.Users, groups, subjectHash);

        if (beaconUser != null && !await ReconcileAccessAsync(jwtPrincipal, settings.Users, beaconUser.Id, roles, groups, subjectHash, cancellationToken))
        {
            return null;
        }

        var displayName = GetClaim(jwtPrincipal, "name") ?? GetClaim(jwtPrincipal, "preferred_username") ?? "user";

        return new McpCaller(
            McpCallerKind.User,
            displayName,
            subjectHash,
            beaconUser?.Id,
            ResolveUserProjects(settings.Users, roles, groups, includeMappedProjects: beaconUser != null && ReconcilesMembers(settings.Users)),
            settings.Users.Scope,
            ResolveUserHostClaims(settings.Users, roles, groups))
        {
            TokensValidAfter = beaconUser?.TokensValidAfter
        };
    }

    /// <summary>
    /// Classifies an Entra token. App-only needs a positive signal — "no <c>scp</c>" alone is not one, since ID tokens
    /// and other scp-less tokens carry the requesting app's <c>azp</c> too:
    /// <list type="bullet">
    /// <item><c>nonce</c> present → ID token, rejected.</item>
    /// <item><c>idtyp=app</c> (the recommended optional claim) → app-only; with <c>scp</c> as well it is contradictory and rejected.</item>
    /// <item><c>scp</c> present → delegated.</item>
    /// <item>No <c>scp</c>, <c>roles</c> present and <c>oid == sub</c> (a service principal's own token) → app-only.</item>
    /// <item>Anything else (e.g. neither <c>scp</c> nor <c>roles</c>) → unrecognized, rejected.</item>
    /// </list>
    /// </summary>
    internal static McpTokenKind ClassifyToken(ClaimsPrincipal principal)
    {
        if (principal.HasClaim(x => x.Type == "nonce"))
        {
            return McpTokenKind.Unrecognized;
        }

        var hasScope = principal.HasClaim(x => x.Type == "scp");
        var idType = GetClaim(principal, "idtyp");
        if (string.Equals(idType, "app", StringComparison.OrdinalIgnoreCase))
        {
            return hasScope ? McpTokenKind.Unrecognized : McpTokenKind.AppOnly;
        }

        if (hasScope)
        {
            return McpTokenKind.Delegated;
        }

        var objectId = GetClaim(principal, "oid");
        var isServicePrincipalSubject = idType == null
            && objectId != null
            && string.Equals(objectId, GetClaim(principal, "sub"), StringComparison.OrdinalIgnoreCase);

        return isServicePrincipalSubject && principal.HasClaim(x => x.Type == "roles")
            ? McpTokenKind.AppOnly
            : McpTokenKind.Unrecognized;
    }

    // Defense in depth: the bearer middleware already validated aud, but a mapper that is handed a principal from a
    // looser validation path (a host override, a misconfiguration) must still refuse tokens minted for another
    // resource. No configured audience → nothing is accepted.
    private bool HasAllowedAudience(ClaimsPrincipal principal)
    {
        var audiences = jwtOptions?.Validation.EffectiveAudiences() ?? [];
        if (audiences.Count == 0)
        {
            return false;
        }

        return principal
            .FindAll("aud")
            .Any(x => audiences.Contains(x.Value, StringComparer.Ordinal));
    }

    private static McpSystemCallerOptions? FindSystem(
        IEnumerable<McpSystemCallerOptions> systems,
        string? objectId,
        string? clientId,
        bool isAppOnly)
    {
        var materialized = systems.ToList();

        if (!string.IsNullOrEmpty(objectId))
        {
            var byObjectId = materialized
                .Where(x => !string.IsNullOrWhiteSpace(x.ObjectId))
                .Where(x => string.Equals(x.ObjectId, objectId, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
            if (byObjectId != null)
            {
                return byObjectId;
            }
        }

        if (!isAppOnly || string.IsNullOrEmpty(clientId))
        {
            return null;
        }

        return materialized
            .Where(x => !string.IsNullOrWhiteSpace(x.ClientId))
            .Where(x => string.Equals(x.ClientId, clientId, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    private static bool IsUserAdmitted(McpUserCallerOptions users, HashSet<string> roles, HashSet<string> groups)
    {
        if (users.RequiredRoles.Count == 0 && users.RequiredGroups.Count == 0)
        {
            // Startup validation already refuses this without the opt-in; re-checked so the mapper fails closed alone.
            return users.AllowAnyTenantUser;
        }

        return users.RequiredRoles.Any(x => roles.Contains(x))
            || users.RequiredGroups.Any(x => groups.Contains(x));
    }

    // The list caps what a user caller reaches (the evaluator then applies memberships), so a project the access
    // mappings made the user a member of must be in it, or its member row would be unreachable over MCP.
    private static List<int> ResolveUserProjects(McpUserCallerOptions users, HashSet<string> roles, HashSet<string> groups, bool includeMappedProjects)
    {
        var grantedByMembership = users.GroupProjects
            .Where(x => roles.Contains(x.Key) || groups.Contains(x.Key))
            .SelectMany(x => x.Value);
        var grantedByMapping = includeMappedProjects
            ? ExternalAccessMappings.GrantOf(users, ExternalAccessMappings.MatchedKeys(users, roles, groups)).Projects.Keys
            : [];

        return users.ProjectIds
            .Concat(grantedByMembership)
            .Concat(grantedByMapping)
            .Distinct()
            .Order()
            .ToList();
    }

    // Opt-in and explicit: only a key the caller holds grants claims, and only the claims listed under it. Computed
    // from the token on every call, so a role removed in Entra stops granting with the caller's next token.
    private static List<Claim> ResolveUserHostClaims(McpUserCallerOptions users, HashSet<string> roles, HashSet<string> groups)
    {
        return users.HostClaimMappings
            .Where(x => roles.Contains(x.Key) || groups.Contains(x.Key))
            .SelectMany(x => x.Value ?? [])
            .Select(x => (x.Type, Value: x.Value ?? string.Empty))
            .Distinct()
            .Select(x => new Claim(x.Type, x.Value))
            .ToList();
    }

    // Entra leaves the groups claim out of a token for a user in too many groups (it sends _claim_names or hasgroups
    // instead). Such a caller matches no group key (fail closed) and sees only "Forbidden", so say why, once an hour
    // per caller.
    private void NoteGroupOverage(ClaimsPrincipal principal, McpUserCallerOptions users, HashSet<string> groups, string subjectHash)
    {
        var mappingsInUse = users.HostClaimMappings.Count > 0 || users.ManageMembership != McpMembershipManagement.Off;
        if (!mappingsInUse || groups.Count > 0)
        {
            return;
        }

        if (!principal.HasClaim(x => x.Type == "_claim_names" || x.Type == "hasgroups"))
        {
            return;
        }

        var cacheKey = BeaconCacheEntries.Key($"mcp-caller-group-overage:{subjectHash}");
        if (cache.TryGetValue(cacheKey, out _))
        {
            return;
        }

        cache.Set(cacheKey, true, BeaconCacheEntries.For(GroupOverageNoteInterval));
        logger.LogInformation(
            "MCP caller {CallerHash}: the token carries no groups claim (group overage), so no group key of Beacon:Mcp:Callers:Users:HostClaimMappings or AccessMappings applies to it and no membership is removed. App role keys still apply.",
            subjectHash);
    }

    private bool ReconcilesMembers(McpUserCallerOptions users)
    {
        return users.ManageMembership != McpMembershipManagement.Off && accessReconciler?.ManagesMembership == true;
    }

    // Brings the user's stored role and memberships to what the token's mappings give, before the caller is returned,
    // so a removal holds on the call that detects it. An unchanged caller (the fingerprint) costs no database work. A
    // token older than the newest one seen for the user changes nothing: it cannot grant back what a newer one removed.
    // Parallel calls of one user take turns through the gate, and a call that waited finds what the one before it
    // applied. False refuses the call: access that could not be brought up to date is never served.
    private async Task<bool> ReconcileAccessAsync(
        ClaimsPrincipal principal,
        McpUserCallerOptions users,
        int userId,
        HashSet<string> roles,
        HashSet<string> groups,
        string subjectHash,
        CancellationToken cancellationToken)
    {
        if (users.ManageMembership == McpMembershipManagement.Off)
        {
            return true;
        }

        if (accessReconciler == null)
        {
            // The mode is on and nothing can apply it: stored rows would never be brought up to date or removed.
            logger.LogWarning(
                "MCP caller {CallerHash} rejected: access mappings are on, but no access reconciler is registered.",
                subjectHash);
            return false;
        }

        var issuedAt = IssuedAt(principal);
        if (issuedAt == null)
        {
            // The reconciler cannot order such a token against the last one applied and changes nothing for it, so the
            // stored rows would never be brought to what the token gives.
            logger.LogInformation(
                "MCP caller {CallerHash} rejected: access mappings are on and the token carries no readable issue time (iat).",
                subjectHash);
            return false;
        }

        var groupsKnown = groups.Count > 0 || !principal.HasClaim(x => x.Type == "_claim_names" || x.Type == "hasgroups");
        var fingerprint = string.Join(
            '\n',
            ExternalAccessMappings.MatchedKeys(users, roles, groups)
                .Prepend(groupsKnown ? "groups" : "overage")
                .Prepend(ExternalAccessMappings.ConfigurationStamp(users)));

        var stateKey = BeaconCacheEntries.Key($"mcp-caller-access:{userId}");
        var olderTokenKey = BeaconCacheEntries.Key($"mcp-caller-older-token:{userId}");
        if (NeedsNoReconciliation(stateKey, olderTokenKey, issuedAt.Value, fingerprint, out var state))
        {
            return true;
        }

        using var turn = accessGate == null ? null : await accessGate.WaitAsync(userId, cancellationToken);
        if (turn != null && NeedsNoReconciliation(stateKey, olderTokenKey, issuedAt.Value, fingerprint, out state))
        {
            return true;
        }

        try
        {
            var result = await accessReconciler.ReconcileAsync(userId, roles, groups, groupsKnown, issuedAt, cancellationToken);
            if (result == ExternalAccessResult.Reconciled)
            {
                var newest = Math.Max(issuedAt.Value.UtcTicks, state?.NewestIssuedAtTicks ?? 0);
                cache.Set(stateKey, new AccessState(fingerprint, newest), BeaconCacheEntries.For(AccessFingerprintDuration));
            }

            if (result == ExternalAccessResult.OlderToken)
            {
                // A newer token was applied (here or on another instance): a token no newer than this one changes nothing
                // either and is not reconciled again for a while. Kept apart from AccessState and its fingerprint, so a
                // newer token is always reconciled.
                var olderThan = cache.TryGetValue(olderTokenKey, out long known)
                    ? Math.Max(known, issuedAt.Value.UtcTicks)
                    : issuedAt.Value.UtcTicks;
                cache.Set(olderTokenKey, olderThan, BeaconCacheEntries.For(AccessFingerprintDuration));
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                "MCP caller {CallerHash} rejected: its roles and memberships could not be brought up to date ({Failure}).",
                subjectHash,
                FailureCodes.Describe(ex));
            return false;
        }
    }

    // True when the token leaves nothing to apply: it is older than the newest token applied, it matches the last
    // reconciled fingerprint, or it is no newer than a token the reconciler found older than the one it last applied.
    private bool NeedsNoReconciliation(string stateKey, string olderTokenKey, DateTimeOffset issuedAt, string fingerprint, out AccessState? state)
    {
        if (cache.TryGetValue(stateKey, out state) && state != null)
        {
            // An older token than the newest one applied changes nothing.
            if (issuedAt.UtcTicks < state.NewestIssuedAtTicks)
            {
                return true;
            }

            if (state.Fingerprint == fingerprint)
            {
                state.NoteIssuedAt(issuedAt);

                return true;
            }
        }

        return cache.TryGetValue(olderTokenKey, out long olderThanTicks) && issuedAt.UtcTicks <= olderThanTicks;
    }

    private static DateTimeOffset? IssuedAt(ClaimsPrincipal principal)
    {
        return long.TryParse(GetClaim(principal, "iat"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0
            && seconds < DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
    }

    // The last reconciled fingerprint of a user and the newest issue time of a token that was applied or matched it: a
    // token whose reconciliation failed never moves it, so an older token is still reconciled after the failure.
    private sealed class AccessState(string fingerprint, long newestIssuedAtTicks)
    {
        private long newestIssuedAtTicks = newestIssuedAtTicks;

        public string Fingerprint { get; } = fingerprint;

        public long NewestIssuedAtTicks => Interlocked.Read(ref newestIssuedAtTicks);

        public void NoteIssuedAt(DateTimeOffset issuedAt)
        {
            var ticks = issuedAt.UtcTicks;
            while (true)
            {
                var seen = Interlocked.Read(ref newestIssuedAtTicks);
                if (ticks <= seen || Interlocked.CompareExchange(ref newestIssuedAtTicks, ticks, seen) == seen)
                {
                    return;
                }
            }
        }
    }

    // The user id and sign-out-everywhere instant are cached for ProvisionedUserCacheDuration: a sign-out everywhere
    // reaches a cached caller's tokens within that minute.
    private async Task<(bool Accepted, ProvisionedUser? User)> ProvisionUserAsync(
        ClaimsPrincipal principal,
        string tenantId,
        string objectId,
        string subjectHash,
        McpUserCallerOptions users,
        CancellationToken cancellationToken)
    {
        if (userManagementService == null)
        {
            logger.LogWarning(
                "MCP caller {CallerHash} accepted without a Beacon user: AutoProvision is on but user management is not enabled.",
                subjectHash);
            return (true, null);
        }

        var cacheKey = BeaconCacheEntries.Key($"mcp-caller-user:{subjectHash}");
        if (cache.TryGetValue(cacheKey, out ProvisionedUser? cachedUser) && cachedUser != null)
        {
            return (true, cachedUser);
        }

        try
        {
            ProvisionedUser user;
            try
            {
                user = await GetOrCreateUserAsync(userManagementService, principal, tenantId, objectId, users, cancellationToken);
            }
            catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
            {
                // A concurrent first request for the same oid inserted the user between our read and our insert:
                // the second attempt reads the row that request created.
                user = await GetOrCreateUserAsync(userManagementService, principal, tenantId, objectId, users, cancellationToken);
            }

            cache.Set(cacheKey, user, BeaconCacheEntries.For(ProvisionedUserCacheDuration));

            return (true, user);
        }
        catch (BeaconException ex)
        {
            // Never the message: it can name the user.
            logger.LogWarning(
                "MCP caller {CallerHash} rejected by user provisioning ({Failure}).",
                subjectHash,
                FailureCodes.Describe(ex));
            return (false, null);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // Still a unique violation once the row of a parallel first call can be read: another user holds the user
            // name or e-mail this one would take.
            logger.LogWarning(
                "MCP caller {CallerHash} rejected by user provisioning: the user could not be created ({Failure}).",
                subjectHash,
                FailureCodes.Describe(ex));
            return (false, null);
        }
    }

    private static async Task<ProvisionedUser> GetOrCreateUserAsync(
        IUserManagementService userService,
        ClaimsPrincipal principal,
        string tenantId,
        string objectId,
        McpUserCallerOptions users,
        CancellationToken cancellationToken)
    {
        var email = GetClaim(principal, "email") ?? GetClaim(principal, "upn");
        var displayName = GetClaim(principal, "name");
        var userName = GetClaim(principal, "preferred_username") ?? email ?? displayName ?? objectId;

        // Keyed on the Entra oid (stable across apps, unlike the pairwise sub) within the tenant. The provider string is
        // tenant-based rather than the issuer so v1 and v2 tokens resolve to the same user.
        var user = await userService.GetOrCreateExternalUserAsync(
            objectId,
            $"entra:{tenantId}",
            userName,
            email,
            displayName,
            users.DefaultRoleName,
            cancellationToken);

        return new ProvisionedUser(user.Id, user.TokensValidAfter);
    }

    private sealed record ProvisionedUser(int Id, DateTime? TokensValidAfter);

    private static string? GetClaim(ClaimsPrincipal principal, string type)
    {
        var value = principal.FindFirst(type)?.Value;

        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static HashSet<string> GetClaimValues(ClaimsPrincipal principal, string type)
    {
        return principal
            .FindAll(type)
            .Select(x => x.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>How <see cref="ConfiguredMcpCallerMapper.ClassifyToken"/> reads an Entra token.</summary>
internal enum McpTokenKind
{
    Unrecognized,
    Delegated,
    AppOnly
}
