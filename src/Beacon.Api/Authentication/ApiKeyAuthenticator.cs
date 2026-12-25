using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities;
using Beacon.Core.Helpers;
using Beacon.Core.Mcp;
using Beacon.Core.Services.Security;

namespace Beacon.Api.Authentication;

/// <summary>
/// Judges the Beacon API key in a request's <c>Authorization: Bearer sk-sem_…</c> header: no such header is no result, a
/// key that is not accepted is a failure carrying a <see cref="BeaconCredentialRefusal"/> (always answered with a 401),
/// and an accepted key is a ticket for the key's principal, capped by its scopes and its owner's current write permission
/// (§1.4) and never carrying a role, so it never holds the Admin bypass. Shared by <see cref="ApiKeyAuthenticationHandler"/>
/// and the retired middleware.
/// </summary>
internal static class ApiKeyAuthenticator
{
    private const string ApiKeyPrefix = "Bearer sk-sem_";
    private const string InvalidKeyDetail = "Invalid or expired API key.";

    private static readonly ConcurrentDictionary<int, byte> ExecuteWithheldWarned = new();

    /// <summary>Whether <paramref name="authorization"/> presents a Beacon API key.</summary>
    public static bool IsApiKeyHeader(string? authorization)
    {
        return authorization != null && authorization.StartsWith(ApiKeyPrefix, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<AuthenticateResult> AuthenticateAsync(HttpContext context, IApiKeyService apiKeyService, ILogger logger)
    {
        var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
        if (!IsApiKeyHeader(authHeader))
        {
            return AuthenticateResult.NoResult();
        }

        var apiKey = authHeader!["Bearer ".Length..].Trim();
        ApiKeyCredential? credential;
        try
        {
            credential = await apiKeyService.ValidateApiKeyAsync(apiKey, context.RequestAborted);
        }
        catch (ApiKeyOwnerInactiveException ex)
        {
            // A genuine key whose owner has not signed in for too long (Beacon:ApiKeys:MaxOwnerInactivityDays): the
            // caller is told why, and the key works again after the owner signs in. Logged by the key store.
            return Refuse(ex.Message);
        }

        // The key store already refuses a key without an active owner; a key without an owner is refused here too, so a
        // replaced IApiKeyService can never make the key id stand in for a user id below.
        if (credential is not { UserId: not null, User: not null })
        {
            return Refuse(InvalidKeyDetail);
        }

        // Scopes: only Read and Execute. A key stored with the retired Admin scope gets Execute, which is all Admin ever
        // granted; anything else stored is dropped. A malformed value, or one that leaves no valid scope (none stored,
        // or only unknown values), rejects the key: a key that grants nothing is not a credential.
        var storedScopes = ApiKeyGrants.ReadScopes(credential.Scopes);
        if (storedScopes is not { Length: > 0 })
        {
            logger.LogWarning(
                "API key {ApiKeyId} refused: {Reason}",
                credential.Id,
                storedScopes == null ? "malformed scopes" : "no valid scopes");
            return Refuse(InvalidKeyDetail);
        }

        // The Execute scope follows the owner's current write permission, by the rule it was issued under: a key whose
        // owner lost the Editor role (or super admin), or whom the authorization provider no longer grants write
        // permission, acts as a Read key until the owner regains it.
        var holdsExecute = storedScopes.Contains(BeaconScopes.Execute);
        var ownerCanWrite = holdsExecute && await OwnerCanWriteAsync(context, credential.User);
        var scopes = ApiKeyGrants.ForOwner(storedScopes, ownerCanWrite);
        if (holdsExecute && !ownerCanWrite)
        {
            WarnOnceWhenExecuteIsWithheld(logger, credential.Id);
        }

        // Update last-used timestamp. Non-critical bookkeeping: a failure here must never block
        // authentication, and it must not run as fire-and-forget on the request-scoped service
        // (the scope — and its DbContext — can dispose before the write completes).
        try
        {
            await apiKeyService.UpdateLastUsedAsync(credential.Id, context.RequestAborted);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Failed to update last-used timestamp for API key {ApiKeyId} ({Failure}).", credential.Id, FailureCodes.Describe(ex));
        }

        // Build claims identity from API key
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, credential.UserId.Value.ToString()),
            new(McpCallerClaimTypes.ApiKeyId, credential.Id.ToString()),
            new(McpCallerClaimTypes.ApiKeyName, credential.Name),
            new(McpCallerClaimTypes.AuthMethod, McpCallerClaimTypes.ApiKeyAuthMethod),
            new(McpCallerClaimTypes.MaxDocumentAudience, credential.MaxDocumentAudience.ToString())
        };

        foreach (var scope in scopes)
        {
            claims.Add(new Claim(McpCallerClaimTypes.Scope, scope));
        }

        // Add project restriction claims
        if (credential.AllowedProjectIds != null)
        {
            claims.Add(new Claim(McpCallerClaimTypes.AllowedProjects, credential.AllowedProjectIds));
        }

        // Add the owner's claims
        claims.Add(new Claim(ClaimTypes.Name, credential.User.DisplayName ?? credential.User.UserName));
        claims.Add(new Claim(McpCallerClaimTypes.UserNameClaim, credential.User.UserName));

        var identity = new ClaimsIdentity(claims, McpCallerClaimTypes.ApiKeyAuthenticationType);

        // Recorded as the request's authentication result, with an expiry one session check away: a realtime hub
        // connection opened with the key is closed then, and reconnecting presents the key again.
        var lifetime = context.RequestServices?.GetService<IOptions<SessionLifetimeOptions>>()?.Value ?? new SessionLifetimeOptions();
        var now = (context.RequestServices?.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var properties = new AuthenticationProperties
        {
            IssuedUtc = now,
            ExpiresUtc = now + lifetime.RealtimeConnectionLifetime
        };
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), properties, McpCallerClaimTypes.ApiKeyAuthenticationType);

        return AuthenticateResult.Success(ticket);
    }

    private static AuthenticateResult Refuse(string detail)
    {
        return AuthenticateResult.Fail(BeaconCredentialRefusal.Unauthorized(detail, answersRequest: true));
    }

    // The rule issuance applies (CreateApiKeyHandler): the owner's own record — super admin, or the Editor role or
    // higher — and the authorization provider. The provider decides about the request's user, so it is asked while the
    // request carries the owner as the signed-in session that issued the key presented them (ExternalId, user name,
    // roles from the user store); the request's previous user is restored afterwards, whatever the provider does. The
    // provider is resolved from the request scope only when it is asked.
    private static async Task<bool> OwnerCanWriteAsync(HttpContext context, BeaconUser owner)
    {
        if (!ApiKeyGrants.OwnerCanWrite(owner.IsSuperAdmin, owner.UserRoles.Select(x => x.Role?.Level ?? 0)))
        {
            return false;
        }

        var authorizationProvider = context.RequestServices.GetRequiredService<IBeaconAuthorizationProvider>();
        var caller = context.User;
        context.User = OwnerPrincipal(owner);
        try
        {
            return await authorizationProvider.HasWritePermissionAsync(context.RequestAborted);
        }
        finally
        {
            context.User = caller;
        }
    }

    // The claims a sign-in builds for the owner (AuthenticatedUserExtensions.ToClaims), from their stored record.
    private static ClaimsPrincipal OwnerPrincipal(BeaconUser owner)
    {
        var claims = new AuthenticatedUser
        {
            UserId = owner.ExternalId,
            UserName = owner.UserName,
            Email = owner.Email,
            DisplayName = owner.DisplayName,
            Roles = owner.UserRoles
                .Where(x => x.Role != null)
                .Select(x => x.Role!.Name)
                .ToList()
        }.ToClaims();

        return new ClaimsPrincipal(new ClaimsIdentity(claims, McpCallerClaimTypes.ApiKeyOwnerAuthenticationType));
    }

    // Once per key per process: the key is used on every request, and the owner's permission rarely changes.
    private static void WarnOnceWhenExecuteIsWithheld(ILogger logger, int apiKeyId)
    {
        if (ExecuteWithheldWarned.TryAdd(apiKeyId, 0))
        {
            logger.LogWarning(
                "API key {ApiKeyId} carries the Execute scope, but its owner has no write permission: it acts as a Read key.",
                apiKeyId);
        }
    }
}
