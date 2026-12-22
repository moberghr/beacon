using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;

namespace Beacon.Api.Authentication;

/// <summary>
/// Which OpenID Connect schemes are registered, and which paths each one answers itself: one rule for the origin check
/// (<c>OriginGuardMiddleware</c>), which lets the identity provider's requests to those paths through, and the startup check
/// (<see cref="OidcPathCollisionCheck"/>), which refuses two schemes on one path.
/// </summary>
internal static class OidcRemotePaths
{
    /// <summary>The names of the registered schemes whose handler is an <see cref="OpenIdConnectHandler"/>.</summary>
    public static async Task<IReadOnlyList<string>> SchemesAsync(IAuthenticationSchemeProvider schemes)
    {
        var requestHandlers = await schemes.GetRequestHandlerSchemesAsync();

        return requestHandlers
            .Where(x => typeof(OpenIdConnectHandler).IsAssignableFrom(x.HandlerType))
            .Select(x => x.Name)
            .ToList();
    }

    /// <summary>
    /// The paths the handler answers itself: its callback, signed-out callback and remote sign-out, those that are set. The
    /// handler compares a request's path to them as <see cref="PathString"/> does, ignoring case.
    /// </summary>
    public static IReadOnlyList<PathString> Of(OpenIdConnectOptions options)
    {
        return new[] { options.CallbackPath, options.SignedOutCallbackPath, options.RemoteSignOutPath }
            .Where(x => x.HasValue)
            .ToList();
    }
}
