using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Helpers;
using Beacon.Core.Mcp;

namespace Beacon.Api.Authentication;

/// <summary>
/// The host user resolver's step (<see cref="IBeaconHostUserResolver"/>), right after
/// <see cref="BeaconAuthenticationMiddleware"/> and only while a resolver is registered. On Beacon's routes a session (any
/// principal but one an API key or bearer token authenticated) is resolved before anything reads its user: one the host
/// allows goes on with the role claims of the stored user in place of its own; one it refuses gets 403, one that cannot be
/// resolved 503. A refused session still reaches the anonymous endpoints, as nobody, so signing out works.
/// </summary>
internal sealed class HostUserResolverMiddleware(
    RequestDelegate next,
    HostUserSessions sessions,
    ILogger<HostUserResolverMiddleware> logger)
{
    internal const string RefusedDetail = "You do not have access to this application.";
    internal const string UnavailableDetail = "Your access could not be checked. Try again later.";

    public async Task InvokeAsync(HttpContext context)
    {
        if (!BeaconRequestPaths.IsBeaconRequest(context)
            || context.User.Identity?.IsAuthenticated != true
            || IsBeaconCredential(context))
        {
            await next(context);
            return;
        }

        HostUserSession session;
        try
        {
            session = await sessions.GetAsync(context.User, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ProjectAccessEvents.HostUserUnresolved,
                "A host session was refused because its user could not be resolved: {Failure}",
                ex is HostUserResolutionException resolution ? resolution.Reason : FailureCodes.Describe(ex));
            await RefuseAsync(context, StatusCodes.Status503ServiceUnavailable, UnavailableDetail);
            return;
        }

        if (!session.IsAllowed)
        {
            logger.LogInformation(
                ProjectAccessEvents.HostUserRefused,
                "Host session refused: {Reason} (user {UserId})",
                session.Refusal,
                session.UserId);
            await RefuseAsync(context, StatusCodes.Status403Forbidden, RefusedDetail);
            return;
        }

        UseStoredRoles(context, session);
        await next(context);
    }

    // An API key or bearer token authenticated this request, by the result Beacon's own step recorded: never by a claim,
    // which a host session could carry too, nor by a host scheme's name.
    private static bool IsBeaconCredential(HttpContext context)
    {
        return context.Features.Get<IAuthenticateResultFeature>() is BeaconAuthenticationFeatures { AuthenticateResult.Ticket.AuthenticationScheme: { } scheme }
            && scheme is McpCallerClaimTypes.ApiKeyAuthenticationType or BeaconJwtAuthenticator.AuthenticationType;
    }

    // The stored user decides: the host's own role claims never reach a policy or the shell. Recorded as the request's
    // result again, so its expiry still closes a hub connection.
    private static void UseStoredRoles(HttpContext context, HostUserSession session)
    {
        var stored = new SessionUser { Id = session.UserId ?? 0, IsActive = true, RoleNames = session.RoleNames };
        var roleMapping = context.RequestServices.GetService<IOptions<RoleMappingOptions>>()?.Value;
        var now = (context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        if (BeaconSessionEvents.WithStoredRoles(context.User, stored, roleMapping, now) is not { } principal)
        {
            return;
        }

        var result = context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult;
        BeaconAuthenticationFeatures.Set(
            context,
            AuthenticateResult.Success(new AuthenticationTicket(
                principal,
                result?.Properties,
                result?.Ticket?.AuthenticationScheme ?? principal.Identity?.AuthenticationType ?? string.Empty)));
    }

    // An answer rather than a login redirect: the host's session is valid, so signing in again would come straight back.
    private async Task RefuseAsync(HttpContext context, int statusCode, string detail)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() != null)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity());
            await next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        if (BeaconApiRequest.Is(context))
        {
            await BeaconAuthenticationResponses.WriteProblemAsync(context, statusCode, detail);
            return;
        }

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(detail, context.RequestAborted);
    }
}
