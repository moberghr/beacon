using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Beacon.Api.Authentication;

/// <summary>
/// Refuses startup when <c>Authentication.HostSchemes</c> names something Beacon cannot authenticate a session with: a
/// blank entry, one of Beacon's own schemes (<c>Cookies</c> included, which is always asked first), a scheme listed twice, or a
/// scheme the host did not register.
/// </summary>
internal sealed class HostSchemesStartupCheck(IServiceProvider services) : IStartupFilter
{
    private const string OptionName = "Authentication.HostSchemes";

    private static readonly HashSet<string> BeaconSchemes = new(
        [.. BeaconAuthenticationDefaults.RegisteredSchemes, BeaconAuthenticationDefaults.OidcScheme],
        StringComparer.OrdinalIgnoreCase);

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        var names = BeaconSessionAuthenticator.HostSchemesOf(services);
        if (names.Count == 0)
        {
            return next;
        }

        var schemes = services.GetService<IAuthenticationSchemeProvider>();
        var failures = new List<string>();
        for (var i = 0; i < names.Count; i++)
        {
            var failure = FailureOf(names, i, schemes);
            if (failure != null)
            {
                failures.Add($"{OptionName}[{i}] {failure}");
            }
        }

        if (failures.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", failures));
        }

        return next;
    }

    private static string? FailureOf(IReadOnlyList<string> names, int index, IAuthenticationSchemeProvider? schemes)
    {
        var name = names[index];
        if (string.IsNullOrWhiteSpace(name))
        {
            return "is blank: name an authentication scheme your application registers.";
        }

        if (name == CookieAuthenticationDefaults.AuthenticationScheme)
        {
            return $"is '{name}', which Beacon always authenticates first: list only your other schemes.";
        }

        if (BeaconSchemes.Contains(name))
        {
            return $"is '{name}', one of Beacon's own schemes: name a scheme your application registers.";
        }

        if (names.Take(index).Contains(name, StringComparer.Ordinal))
        {
            return $"names '{name}' a second time.";
        }

        return schemes?.GetSchemeAsync(name).GetAwaiter().GetResult() == null
            ? $"names '{name}', which is not a registered authentication scheme (names are case-sensitive): register it with AddAuthentication()."
            : null;
    }
}
