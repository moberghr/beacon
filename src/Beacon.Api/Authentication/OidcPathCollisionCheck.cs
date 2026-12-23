using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Helpers;

namespace Beacon.Api.Authentication;

/// <summary>
/// Refuses startup when another OpenID Connect scheme answers one of the paths Beacon's single sign-on answers (its
/// callback, signed-out callback or front-channel sign-out): the first scheme registered would take every request on that
/// path, so one of the two sign-ins could never complete. The message names both schemes, the path and how to move it.
/// <para>
/// Options are built through <see cref="IOptionsFactory{TOptions}"/>, never <see cref="IOptionsMonitor{TOptions}"/>: the
/// monitor keeps what it builds (an exception too) for the life of the process, and the handlers must build their own at
/// first use as before. A host scheme whose options cannot be built here is skipped with a Warning; Beacon's own options
/// failing to build fails startup, as its sign-in would fail at the first use.
/// </para>
/// </summary>
internal sealed class OidcPathCollisionCheck(
    IAuthenticationSchemeProvider schemes,
    IOptionsFactory<OpenIdConnectOptions> optionsFactory,
    ILogger<OidcPathCollisionCheck> logger) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        var names = OidcRemotePaths.SchemesAsync(schemes).GetAwaiter().GetResult();
        if (!names.Contains(BeaconAuthenticationDefaults.OidcScheme))
        {
            return next;
        }

        var beacon = optionsFactory.Create(BeaconAuthenticationDefaults.OidcScheme);
        var beaconPaths = OidcRemotePaths.Of(beacon);
        foreach (var name in names.Where(x => x != BeaconAuthenticationDefaults.OidcScheme))
        {
            IReadOnlyList<PathString> paths;
            try
            {
                paths = OidcRemotePaths.Of(optionsFactory.Create(name));
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "The OpenID Connect scheme {Scheme} could not be configured at startup ({Failure}), so its paths were not " +
                    "compared with those of Beacon's single sign-on.",
                    name,
                    FailureCodes.Describe(ex));
                continue;
            }

            var shared = beaconPaths.FirstOrDefault(x => paths.Contains(x));
            if (shared.HasValue)
            {
                throw new InvalidOperationException(
                    $"Beacon's single sign-on ({BeaconAuthenticationDefaults.OidcScheme}) and the authentication scheme '{name}' both " +
                    $"answer {shared}, and only one of them would receive the requests there. {Fix(beacon, shared, name)}");
            }
        }

        return next;
    }

    private static string Fix(OpenIdConnectOptions beacon, PathString shared, string name)
    {
        var section = OidcAuthenticationOptions.SectionName;
        if (beacon.CallbackPath == shared)
        {
            return $"Set {section}:{nameof(OidcAuthenticationOptions.CallbackPath)} to another path and register it with the " +
                $"identity provider, or change that path on the '{name}' scheme.";
        }

        if (beacon.RemoteSignOutPath == shared)
        {
            return $"Set {section}:{nameof(OidcAuthenticationOptions.FrontChannelLogoutPath)} to another path, turn off " +
                $"{section}:{nameof(OidcAuthenticationOptions.EnableFrontChannelLogout)}, or change that path on the '{name}' scheme.";
        }

        return $"Beacon's signed-out callback path is fixed: change that path on the '{name}' scheme.";
    }
}
