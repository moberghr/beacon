using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Services.Embed;

namespace Beacon.Api.Authentication;

/// <summary>
/// The one place that picks the browser session of a Beacon request: the <c>Cookies</c> scheme first, then the host's own
/// schemes in <see cref="Beacon.Core.Configuration.AuthenticationOptions.HostSchemes"/>, in order, the first that succeeds deciding. The authentication
/// step (<see cref="BeaconAuthenticationMiddleware"/>) and, while host schemes are named, the realtime hub
/// (<see cref="BeaconSessionAuthenticationHandler"/>) both ask it. A host scheme is never asked on a request that carries
/// an <c>Authorization: Bearer</c> header, accepted or not, and never stands for a scoped caller: a principal carrying the
/// marks of a Beacon API key, MCP caller or embed grant is ignored. Callers check <see cref="BeaconRequestPaths"/> first.
/// </summary>
internal static class BeaconSessionAuthenticator
{
    private const string BearerScheme = "Bearer";

    private const string LoggerName = "Beacon.Api.Authentication.BeaconSessionAuthenticator";

    // The host schemes already warned about in this process.
    private static readonly ConcurrentDictionary<string, bool> WarnedSchemes = new(StringComparer.Ordinal);

    /// <summary>The host's schemes Beacon authenticates on its own routes; empty unless the host names them.</summary>
    public static IReadOnlyList<string> HostSchemesOf(IServiceProvider? services)
    {
        return services?.GetService<BeaconConfiguration>()?.Authentication.HostSchemes ?? [];
    }

    public static async Task<AuthenticateResult> AuthenticateAsync(HttpContext context)
    {
        // A host without the cookie scheme (its own sign-in, such as ASP.NET Identity) has no such session to read.
        var schemes = context.RequestServices.GetService<IAuthenticationSchemeProvider>();
        if (schemes == null || await schemes.GetSchemeAsync(CookieAuthenticationDefaults.AuthenticationScheme) != null)
        {
            var session = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (session.Succeeded)
            {
                return session;
            }
        }

        var hostSchemes = HostSchemesOf(context.RequestServices);
        if (hostSchemes.Count == 0 || CarriesBearerHeader(context))
        {
            return AuthenticateResult.NoResult();
        }

        foreach (var scheme in hostSchemes)
        {
            var result = await context.AuthenticateAsync(scheme);
            if (!result.Succeeded || result.Principal.Identity?.IsAuthenticated != true)
            {
                continue;
            }

            if (BeaconScopes.IsScopedCaller(result.Principal) || EmbedPrincipal.ClaimsToBeEmbed(result.Principal))
            {
                WarnOnce(context, scheme);
                continue;
            }

            return BeaconSessionEvents.IsHubRequest(context)
                ? WithHubExpiry(context, result)
                : result;
        }

        return AuthenticateResult.NoResult();
    }

    // Any bearer header, also one Beacon does not read (bearer tokens off, an empty token): a program's credential is never
    // answered with a browser session of the host.
    private static bool CarriesBearerHeader(HttpContext context)
    {
        return context.Request.Headers.Authorization
            .Any(x => x?.TrimStart().StartsWith(BearerScheme, StringComparison.OrdinalIgnoreCase) == true);
    }

    // A hub connection outlives the request that opened it. Beacon cannot tell when the host ends its session, so the
    // connection closes at the interval a Beacon session is checked at, and the client reconnects through the host's scheme.
    private static AuthenticateResult WithHubExpiry(HttpContext context, AuthenticateResult result)
    {
        var services = context.RequestServices;
        var lifetime = services.GetService<IOptions<SessionLifetimeOptions>>()?.Value ?? new SessionLifetimeOptions();
        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var recheckAt = now + lifetime.RealtimeConnectionLifetime;
        var properties = result.Properties?.Clone() ?? new AuthenticationProperties();
        if (properties.ExpiresUtc == null || properties.ExpiresUtc > recheckAt)
        {
            properties.ExpiresUtc = recheckAt;
        }

        return AuthenticateResult.Success(new AuthenticationTicket(result.Principal!, properties, result.Ticket!.AuthenticationScheme));
    }

    private static void WarnOnce(HttpContext context, string scheme)
    {
        if (!WarnedSchemes.TryAdd(scheme, true))
        {
            return;
        }

        context.RequestServices
            .GetService<ILoggerFactory>()?
            .CreateLogger(LoggerName)
            .LogWarning(
                "The host authentication scheme {Scheme} produced a principal with the claims of a Beacon API key, MCP caller or " +
                "embed grant. Beacon ignores it: a host scheme signs people in, never a scoped caller.",
                scheme);
    }
}
