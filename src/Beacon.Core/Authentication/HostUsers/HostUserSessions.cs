using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Beacon.Core.Authorization;
using Beacon.Core.Services;
using Beacon.Core.Services.Embed;

namespace Beacon.Core.Authentication;

/// <summary>What the host user resolver made of a session.</summary>
/// <param name="Refusal">Why the session may not use Beacon (a fixed code, for the log); null when it may.</param>
/// <param name="UserId">The stored user, when there is one.</param>
/// <param name="RoleNames">The names of every role the stored user holds, whoever gave it; empty for a refused session.</param>
internal sealed record HostUserSession(string? Refusal, int? UserId, IReadOnlyList<string> RoleNames)
{
    public bool IsAllowed => Refusal == null;

    public static HostUserSession Refused(string reason, int? userId = null) => new(reason, userId, []);
}

/// <summary>Why a session is refused although nothing failed. Codes only: they are logged.</summary>
internal static class HostUserRefusals
{
    public const string NoIdentifier = "no_name_identifier";
    public const string ScopedCallerClaims = "scoped_caller_claims";
    public const string RefusedByHost = "refused_by_host";
    public const string DisabledInBeacon = "disabled_in_beacon";
    public const string Archived = "archived";
    public const string InternalUser = "internal_user";
    public const string OtherIdentityProvider = "other_identity_provider";
}

/// <summary>
/// The resolver's answer cannot be used, or what it says cannot be stored; the request is refused. The reason is a fixed
/// code without any value, so it can be logged.
/// </summary>
internal sealed class HostUserResolutionException(string reason) : Exception($"The host user could not be resolved: {reason}.")
{
    public string Reason { get; } = reason;
}

/// <summary>
/// Asks the host's <see cref="IBeaconHostUserResolver"/> who a session is and brings the stored user in line
/// (<see cref="HostUserSynchronizer"/>), at most once per session user and <see cref="HostUserResolverOptions.CacheDuration"/>
/// in this process. The parallel first requests of one person wait for one resolution. A failure is thrown and never kept.
/// </summary>
internal sealed class HostUserSessions(
    IServiceScopeFactory scopes,
    IMemoryCache cache,
    HostUserResolverRegistration registration)
{
    // A bounded set of locks shared by all users: two users rarely wait for each other, and nothing grows.
    private readonly SemaphoreSlim[] _locks = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async Task<HostUserSession> GetAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        // A session that carries the marks of a scoped caller would be read as that caller after this step.
        if (BeaconScopes.IsScopedCaller(principal) || EmbedPrincipal.ClaimsToBeEmbed(principal))
        {
            return HostUserSession.Refused(HostUserRefusals.ScopedCallerClaims);
        }

        if (BeaconUserLookup.Of(principal).ExternalId is not { } externalId || string.IsNullOrWhiteSpace(externalId))
        {
            return HostUserSession.Refused(HostUserRefusals.NoIdentifier);
        }

        // The authentication type too: a host may answer differently for the same id signed in another way.
        var key = BeaconCacheEntries.Key($"host-user:{principal.Identity?.AuthenticationType}:{externalId}");
        if (cache.TryGetValue(key, out HostUserSession? cached) && cached != null)
        {
            return cached;
        }

        // By the external id alone, so two sign-ins of one person never write the user at the same time.
        var gate = _locks[(uint)StringComparer.Ordinal.GetHashCode(externalId) % (uint)_locks.Length];
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(key, out cached) && cached != null)
            {
                return cached;
            }

            var session = await ResolveAsync(principal, externalId, cancellationToken);
            if (registration.Options.CacheDuration > TimeSpan.Zero)
            {
                cache.Set(key, session, BeaconCacheEntries.For(registration.Options.CacheDuration));
            }

            return session;
        }
        finally
        {
            gate.Release();
        }
    }

    // In a scope of its own: nothing the resolver touches fixes the request's caller before its user exists, and the
    // host's tracked entities stay out of the request's.
    private async Task<HostUserSession> ResolveAsync(ClaimsPrincipal principal, string externalId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var hostUser = await scope.ServiceProvider
            .GetRequiredService<IBeaconHostUserResolver>()
            .ResolveAsync(principal, cancellationToken);
        var synchronizer = scope.ServiceProvider.GetRequiredService<HostUserSynchronizer>();

        return hostUser == null
            ? await synchronizer.DisableAsync(externalId, cancellationToken)
            : await synchronizer.SyncAsync(externalId, hostUser, cancellationToken);
    }
}
