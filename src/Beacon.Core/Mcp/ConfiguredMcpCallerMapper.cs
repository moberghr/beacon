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
using Beacon.Core.SecurityAudit;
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
/// With <see cref="McpCallerOptions.Oidc"/> set, the token is a person's access token of that provider instead, judged by
/// <see cref="McpOidcTokenRules"/>: user mode only, with the roles and groups of the claims the options name.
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
    ISecurityAuditRecorder? auditRecorder = null,
    IMcpCallerGrantsProvider? grantsProvider = null,
    McpAccessReconcileGate? accessGate = null) : IMcpCallerMapper
{
    /// <summary>A validated token was mapped to no caller; the message carries its <see cref="McpCallerRefusalCodes"/> code.</summary>
    public static readonly EventId RefusedEvent = new(9129, "McpCallerRefused");

    /// <summary>At most this many refusals a minute, in this process, are written to the security audit trail.</summary>
    internal const int MaxRefusalEventsPerMinute = 60;

    // One Warning per reason and interval; further refusals for the same reason are logged at Information.
    private static readonly TimeSpan RefusalWarningInterval = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan RefusalEventWindow = TimeSpan.FromMinutes(1);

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
        if (settings.Oidc != null)
        {
            return await MapOidcAsync(jwtPrincipal, settings, settings.Oidc, cancellationToken);
        }

        var tenantId = GetClaim(jwtPrincipal, "tid");
        if (tenantId == null || !settings.AllowedTenants.Contains(tenantId, StringComparer.OrdinalIgnoreCase))
        {
            return await RefuseAsync(
                McpCallerRefusalCodes.TenantNotAllowed,
                "the token's tenant is missing or not in Beacon:Mcp:Callers:AllowedTenants",
                jwtPrincipal,
                subjectHash: null,
                cancellationToken);
        }

        if (!HasAllowedAudience(jwtPrincipal))
        {
            return await RefuseAsync(
                McpCallerRefusalCodes.AudienceNotAllowed,
                "the token's audience is not one of Beacon's configured bearer audiences",
                jwtPrincipal,
                subjectHash: null,
                cancellationToken);
        }

        var objectId = GetClaim(jwtPrincipal, "oid");
        var clientId = GetClaim(jwtPrincipal, "azp") ?? GetClaim(jwtPrincipal, "appid");
        var subject = objectId ?? clientId ?? GetClaim(jwtPrincipal, "sub");
        if (string.IsNullOrEmpty(subject))
        {
            return await RefuseAsync(
                McpCallerRefusalCodes.SubjectMissing,
                "the token has no oid, azp/appid or sub claim",
                jwtPrincipal,
                subjectHash: null,
                cancellationToken);
        }

        var subjectHash = subjectHasher.Hash(tenantId, subject);
        var tokenKind = ClassifyToken(jwtPrincipal);
        if (tokenKind == McpTokenKind.Unrecognized)
        {
            return await RefuseAsync(
                McpCallerRefusalCodes.NotAccessToken,
                "not a delegated or app-only access token (ID token or unclassifiable)",
                jwtPrincipal,
                subjectHash,
                cancellationToken);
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
                    .ToList())
            {
                MaxDocumentAudience = system.MaxDocumentAudience
            };
        }

        if (isAppOnly)
        {
            return await RefuseAsync(
                McpCallerRefusalCodes.SystemNotConfigured,
                "an app-only token whose client or object id is not in Beacon:Mcp:Callers:Systems",
                jwtPrincipal,
                subjectHash,
                cancellationToken);
        }

        if (!settings.Users.Enabled)
        {
            return await RefuseAsync(
                McpCallerRefusalCodes.UserCallersOff,
                "a user token while Beacon:Mcp:Callers:Users:Enabled is off",
                jwtPrincipal,
                subjectHash,
                cancellationToken);
        }

        if (string.IsNullOrEmpty(objectId))
        {
            return await RefuseAsync(
                McpCallerRefusalCodes.SubjectMissing,
                "a user token without an oid claim",
                jwtPrincipal,
                subjectHash,
                cancellationToken);
        }

        return await MapUserAsync(
            jwtPrincipal,
            settings,
            EntraIdentity(jwtPrincipal, tenantId, objectId),
            GetClaimValues(jwtPrincipal, "roles"),
            GetClaimValues(jwtPrincipal, "groups"),
            subjectHash,
            cancellationToken);
    }

    // A person's token of the configured OpenID Connect provider. There are no systems here: a client's own token is refused.
    private async Task<McpCaller?> MapOidcAsync(
        ClaimsPrincipal jwtPrincipal,
        McpCallerOptions settings,
        McpOidcOptions oidc,
        CancellationToken cancellationToken)
    {
        var verdict = McpOidcTokenRules.Judge(jwtPrincipal, oidc);
        var subjectHash = verdict.Subject == null ? null : subjectHasher.Hash(oidc.Authority, verdict.Subject);
        if (verdict.Refusal != null || subjectHash == null)
        {
            return await RefuseAsync(
                verdict.Refusal ?? McpCallerRefusalCodes.SubjectMissing,
                verdict.Explanation,
                jwtPrincipal,
                subjectHash,
                cancellationToken);
        }

        if (!settings.Users.Enabled)
        {
            return await RefuseAsync(
                McpCallerRefusalCodes.UserCallersOff,
                "a user token while Beacon:Mcp:Callers:Users:Enabled is off",
                jwtPrincipal,
                subjectHash,
                cancellationToken);
        }

        return await MapUserAsync(
            jwtPrincipal,
            settings,
            OidcIdentity(jwtPrincipal, oidc.Authority, verdict.Subject!, subjectHash),
            OidcClaimValues(jwtPrincipal, oidc.RolesClaim),
            OidcClaimValues(jwtPrincipal, oidc.GroupsClaim),
            subjectHash,
            cancellationToken);
    }

    private async Task<McpCaller?> MapUserAsync(
        ClaimsPrincipal jwtPrincipal,
        McpCallerOptions settings,
        ExternalIdentity identity,
        HashSet<string> roles,
        HashSet<string> groups,
        string subjectHash,
        CancellationToken cancellationToken)
    {
        // The grants in force: the configured ones plus those stored in Beacon. Who is admitted is configuration only.
        McpUserCallerOptions users;
        try
        {
            users = grantsProvider == null
                ? settings.Users
                : await grantsProvider.GetEffectiveUsersAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without the stored grants the caller's projects are not known: refused, never served with fewer or more.
            return await RefuseAsync(
                McpCallerRefusalCodes.GrantsUnavailable,
                $"the stored caller grants could not be read ({FailureCodes.Describe(ex)})",
                jwtPrincipal,
                subjectHash,
                cancellationToken);
        }

        if (!IsUserAdmitted(users, roles, groups))
        {
            return await RefuseAsync(
                McpCallerRefusalCodes.RoleOrGroupMissing,
                "the user holds none of the required app roles or groups",
                jwtPrincipal,
                subjectHash,
                cancellationToken);
        }

        ProvisionedUser? beaconUser = null;
        if (users.AutoProvision)
        {
            var provisioning = await ProvisionUserAsync(identity, subjectHash, users, cancellationToken);
            if (!provisioning.Accepted)
            {
                return await RefuseAsync(
                    McpCallerRefusalCodes.ProvisioningRefused,
                    "no Beacon user could be found or created for the caller",
                    jwtPrincipal,
                    subjectHash,
                    cancellationToken);
            }

            beaconUser = provisioning.User;
        }

        NoteGroupOverage(jwtPrincipal, users, groups, subjectHash);

        if (beaconUser != null)
        {
            var refusal = await ReconcileAccessAsync(jwtPrincipal, users, beaconUser.Id, roles, groups, subjectHash, cancellationToken);
            if (refusal != null)
            {
                return await RefuseAsync(
                    refusal,
                    "the user's roles and memberships could not be brought up to date",
                    jwtPrincipal,
                    subjectHash,
                    cancellationToken);
            }
        }

        var displayName = GetClaim(jwtPrincipal, "name") ?? GetClaim(jwtPrincipal, "preferred_username") ?? "user";

        return new McpCaller(
            McpCallerKind.User,
            displayName,
            subjectHash,
            beaconUser?.Id,
            ResolveUserProjects(users, roles, groups, includeMappedProjects: beaconUser != null && ReconcilesMembers(users)),
            users.Scope,
            ResolveUserHostClaims(users, roles, groups))
        {
            TokensValidAfter = beaconUser?.TokensValidAfter,
            MaxDocumentAudience = users.MaxDocumentAudience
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

    /// <summary>
    /// The <c>Systems</c> entry <paramref name="token"/> belongs to, for a caller that is not mapped (the REST session of a
    /// bearer token) and may only be narrowed by it: matched as <see cref="MapAsync"/> matches it, except that a token it
    /// would refuse as unrecognized is matched by its client too. Reads the token only.
    /// </summary>
    internal static McpSystemCallerOptions? SystemOf(ClaimsPrincipal token, IEnumerable<McpSystemCallerOptions> systems)
    {
        return FindSystem(
            systems,
            GetClaim(token, "oid"),
            GetClaim(token, "azp") ?? GetClaim(token, "appid"),
            isAppOnly: ClassifyToken(token) != McpTokenKind.Delegated);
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
    // applied. A refusal code refuses the call: access that could not be brought up to date is never served.
    private async Task<string?> ReconcileAccessAsync(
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
            return null;
        }

        if (accessReconciler == null)
        {
            // The mode is on and nothing can apply it: stored rows would never be brought up to date or removed.
            logger.LogWarning(
                "MCP caller {CallerHash} rejected: access mappings are on, but no access reconciler is registered.",
                subjectHash);
            return McpCallerRefusalCodes.AccessReconcilerMissing;
        }

        var issuedAt = IssuedAt(principal);
        if (issuedAt == null)
        {
            // The reconciler cannot order such a token against the last one applied and changes nothing for it, so the
            // stored rows would never be brought to what the token gives.
            logger.LogInformation(
                "MCP caller {CallerHash} rejected: access mappings are on and the token carries no readable issue time (iat).",
                subjectHash);
            return McpCallerRefusalCodes.AccessNotUpdated;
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
            return null;
        }

        using var turn = accessGate == null ? null : await accessGate.WaitAsync(userId, cancellationToken);
        if (turn != null && NeedsNoReconciliation(stateKey, olderTokenKey, issuedAt.Value, fingerprint, out state))
        {
            return null;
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

            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                "MCP caller {CallerHash} rejected: its roles and memberships could not be brought up to date ({Failure}).",
                subjectHash,
                FailureCodes.Describe(ex));
            return McpCallerRefusalCodes.AccessNotUpdated;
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
        ExternalIdentity identity,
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
                user = await GetOrCreateUserAsync(userManagementService, identity, users, cancellationToken);
            }
            catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
            {
                // A concurrent first request for the same oid inserted the user between our read and our insert:
                // the second attempt reads the row that request created.
                user = await GetOrCreateUserAsync(userManagementService, identity, users, cancellationToken);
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
        ExternalIdentity identity,
        McpUserCallerOptions users,
        CancellationToken cancellationToken)
    {
        var user = await userService.GetOrCreateExternalUserAsync(
            identity.ExternalId,
            identity.Provider,
            identity.UserName,
            identity.Email,
            identity.DisplayName,
            users.DefaultRoleName,
            cancellationToken);

        // An OpenID Connect sub is case-sensitive; a case-insensitive database collation must not make two people one.
        if (identity.IsCaseSensitive && !string.Equals(user.ExternalId, identity.ExternalId, StringComparison.Ordinal))
        {
            throw new BeaconException("The stored user belongs to another subject.");
        }

        return new ProvisionedUser(user.Id, user.TokensValidAfter);
    }

    // Keyed on the Entra oid (stable across apps, unlike the pairwise sub) within the tenant. The provider string is
    // tenant-based rather than the issuer so v1 and v2 tokens resolve to the same user.
    private static ExternalIdentity EntraIdentity(ClaimsPrincipal principal, string tenantId, string objectId)
    {
        var email = GetClaim(principal, "email") ?? GetClaim(principal, "upn");
        var displayName = GetClaim(principal, "name");
        var userName = GetClaim(principal, "preferred_username") ?? email ?? displayName ?? objectId;

        return new ExternalIdentity(objectId, $"entra:{tenantId}", userName, email, displayName, IsCaseSensitive: false);
    }

    // Keyed on the subject and the issuer, as single sign-on stores its users: someone who also signs in to Beacon with this
    // provider is one Beacon user, so disabling them or signing them out everywhere holds for their MCP tokens too. An
    // e-mail address the provider has not verified is anybody's claim and is left out.
    private static ExternalIdentity OidcIdentity(ClaimsPrincipal principal, string issuer, string subject, string subjectHash)
    {
        var isEmailVerified = string.Equals(BearerUserBinding.ExactClaim(principal, "email_verified"), "true", StringComparison.OrdinalIgnoreCase);
        var email = isEmailVerified ? Within(BearerUserBinding.ExactClaim(principal, "email"), 255) : null;
        var displayName = Within(BearerUserBinding.ExactClaim(principal, "name"), 200);
        var userName = Within(BearerUserBinding.ExactClaim(principal, "preferred_username"), 100)
            ?? Within(email, 100)
            ?? Within(displayName, 100)
            ?? Within(subject, 100)
            ?? $"oidc-{subjectHash[..32]}";

        return new ExternalIdentity(subject, issuer, userName, email, displayName, IsCaseSensitive: true);
    }

    // The columns' lengths (BeaconContext.UserManagement); a longer value is left out rather than failing the call.
    private static string? Within(string? value, int maxLength)
    {
        return value?.Length <= maxLength ? value : null;
    }

    private static HashSet<string> OidcClaimValues(ClaimsPrincipal principal, string? claim)
    {
        return (claim == null ? [] : BearerUserBinding.ExactClaims(principal, claim))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private sealed record ExternalIdentity(
        string ExternalId,
        string Provider,
        string UserName,
        string? Email,
        string? DisplayName,
        bool IsCaseSensitive);

    private sealed record ProvisionedUser(int Id, DateTime? TokensValidAfter);

    // Says why in the log and the security audit trail, never to the client: the code, the caller's keyed hash and the
    // token's tenant id (only when it is a GUID). Always answers "no caller".
    private async Task<McpCaller?> RefuseAsync(
        string code,
        string explanation,
        ClaimsPrincipal principal,
        string? subjectHash,
        CancellationToken cancellationToken)
    {
        var warningKey = BeaconCacheEntries.Key($"mcp-caller-refusal-warned:{code}");
        var level = LogLevel.Information;
        if (!cache.TryGetValue(warningKey, out _))
        {
            cache.Set(warningKey, true, BeaconCacheEntries.For(RefusalWarningInterval));
            level = LogLevel.Warning;
        }

        logger.Log(
            level,
            RefusedEvent,
            "MCP caller {CallerHash} refused: {Reason} ({Explanation}; tenant {TenantId}). Further refusals for this reason within a minute are logged at Information.",
            subjectHash ?? "-",
            code,
            explanation,
            Guid.TryParse(GetClaim(principal, "tid"), out var tenantId) ? tenantId.ToString() : "-");

        if (auditRecorder == null || !TryClaimRefusalEvent())
        {
            return null;
        }

        await auditRecorder.RecordAsync(
            new SecurityAuditEntry(SecurityAuditActions.McpCallerRefused)
                .Ending(SecurityAuditOutcomes.Refused)
                .By(subjectHash == null ? SecurityAuditActor.Anonymous : SecurityAuditActor.OfCaller(subjectHash))
                .With(new SecurityAuditDetails().AddCode("reason", code)),
            cancellationToken);

        return null;
    }

    private bool TryClaimRefusalEvent()
    {
        var key = BeaconCacheEntries.Key("mcp-caller-refusal-events");
        if (!cache.TryGetValue(key, out RefusalEventCounter? counter) || counter == null)
        {
            // Two first refusals at once may each start a counter; the cap is then exceeded by at most that race.
            counter = new RefusalEventCounter();
            cache.Set(key, counter, BeaconCacheEntries.For(RefusalEventWindow));
        }

        return counter.TryClaim();
    }

    private sealed class RefusalEventCounter
    {
        private int _used;

        public bool TryClaim()
        {
            return Interlocked.Increment(ref _used) <= MaxRefusalEventsPerMinute;
        }
    }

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
