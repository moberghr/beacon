using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Beacon.Api.Authentication;

/// <summary>
/// The <see cref="BeaconAuthenticationDefaults.SessionScheme"/> scheme, registered only while the host names schemes of its
/// own (<c>Authentication.HostSchemes</c>): the session <see cref="BeaconSessionAuthenticator"/> picks, for the realtime hub,
/// whose attribute otherwise names the <c>Cookies</c> scheme alone. It authenticates nothing outside Beacon's routes
/// (<see cref="BeaconRequestPaths"/>, checked first) and answers a challenge or a refusal with Beacon's problem body.
/// </summary>
internal sealed class BeaconSessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!BeaconRequestPaths.IsBeaconRequest(Context))
        {
            return AuthenticateResult.NoResult();
        }

        return await BeaconSessionAuthenticator.AuthenticateAsync(Context);
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        return BeaconAuthenticationResponses.WriteProblemAsync(Context, StatusCodes.Status401Unauthorized);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        return BeaconAuthenticationResponses.WriteProblemAsync(Context, StatusCodes.Status403Forbidden);
    }
}

internal static class BeaconSessionSchemeExtensions
{
    /// <summary>
    /// The registrations behind <c>Authentication.HostSchemes</c>: the startup check of the named schemes and, only while
    /// some are named, the session scheme. Called by every registration that brings Beacon's authentication or policies.
    /// </summary>
    public static IServiceCollection AddBeaconHostSchemes(this IServiceCollection services)
    {
        if (services.Any(x => x.ServiceType == typeof(BeaconSessionAuthenticationHandler)))
        {
            return services;
        }

        services.AddTransient<BeaconSessionAuthenticationHandler>();
        services.AddTransient<IStartupFilter, HostSchemesStartupCheck>();
        services.AddOptions<Microsoft.AspNetCore.Authentication.AuthenticationOptions>()
            .PostConfigure<IServiceProvider>((options, provider) =>
            {
                if (BeaconSessionAuthenticator.HostSchemesOf(provider).Count == 0)
                {
                    return;
                }

                // Before the scheme is added: a host's only scheme stays its default.
                AuthServiceExtensions.KeepHostDefaultScheme(options);
                options.AddScheme<BeaconSessionAuthenticationHandler>(BeaconAuthenticationDefaults.SessionScheme, null);
            });

        return services;
    }

    /// <summary>
    /// While the host names schemes, the hub authenticates the session scheme in place of the <c>Cookies</c> scheme its
    /// attribute names. Without them its metadata is left as it is.
    /// </summary>
    public static TBuilder WithBeaconHostSchemes<TBuilder>(this TBuilder builder, IServiceProvider services)
        where TBuilder : IEndpointConventionBuilder
    {
        if (BeaconSessionAuthenticator.HostSchemesOf(services).Count == 0)
        {
            return builder;
        }

        builder.Add(x =>
        {
            for (var i = 0; i < x.Metadata.Count; i++)
            {
                if (x.Metadata[i] is AuthorizeAttribute { AuthenticationSchemes: CookieAuthenticationDefaults.AuthenticationScheme })
                {
                    x.Metadata[i] = new AuthorizeAttribute { AuthenticationSchemes = BeaconAuthenticationDefaults.SessionScheme };
                }
            }
        });

        return builder;
    }
}
