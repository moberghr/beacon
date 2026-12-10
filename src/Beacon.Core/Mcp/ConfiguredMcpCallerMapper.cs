using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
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
    JwtAuthenticationOptions? jwtOptions = null) : IMcpCallerMapper
{
    private readonly IUserManagementService? userManagementService = registeredUserManagementService.OrNull();

    // Short on purpose: within this window a disabled Beacon user's caller is still mapped (not provisioned again), but
    // project access reads the user's live state on every request, so from its next call it reaches no project.
    private static readonly TimeSpan ProvisionedUserCacheDuration = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan GroupOverageNoteInterval = TimeSpan.FromHours(1);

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

        var displayName = GetClaim(jwtPrincipal, "name") ?? GetClaim(jwtPrincipal, "preferred_username") ?? "user";

        return new McpCaller(
            McpCallerKind.User,
            displayName,
            subjectHash,
            beaconUser?.Id,
            ResolveUserProjects(settings.Users, roles, groups),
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

    private static List<int> ResolveUserProjects(McpUserCallerOptions users, HashSet<string> roles, HashSet<string> groups)
    {
        var grantedByMembership = users.GroupProjects
            .Where(x => roles.Contains(x.Key) || groups.Contains(x.Key))
            .SelectMany(x => x.Value);

        return users.ProjectIds
            .Concat(grantedByMembership)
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
        if (users.HostClaimMappings.Count == 0 || groups.Count > 0)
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
            "MCP caller {CallerHash}: the token carries no groups claim (group overage), so no group key of Beacon:Mcp:Callers:Users:HostClaimMappings applies to it. App role keys still apply.",
            subjectHash);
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
            logger.LogWarning("MCP caller {CallerHash} rejected by user provisioning: {Reason}", subjectHash, ex.Message);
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
