using Beacon.Api.Authentication;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// <see cref="OidcPathCollisionCheck"/>: a host's own OpenID Connect sign-in may sit beside Beacon's single sign-on, but
/// never on one of its paths, where only the first handler registered would receive the requests.
/// </summary>
[TestFixture]
public class OidcPathCollisionCheckTests
{
    private const string HostScheme = OpenIdConnectDefaults.AuthenticationScheme;

    [Test]
    public async Task HostSignInOnTheFrameworkDefaults_BesideBeaconOnItsDefaults_Starts()
    {
        await using var host = await StartAsync(Beacon(), x => AddHostSignIn(x));

        host.App.Should().NotBeNull();
        host.Logs.Should().NotContain(x => x.Message.Contains("could not be configured at startup"));
    }

    [Test]
    public async Task BeaconCallbackOnTheHostsCallback_FailsStartup_PointingAtCallbackPath()
    {
        var start = () => StartAsync(Beacon(callbackPath: "/signin-oidc"), x => AddHostSignIn(x));

        (await start.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage($"*Beacon.Oidc*'{HostScheme}'*/signin-oidc*Beacon:Authentication:Oidc:CallbackPath*");
    }

    [Test]
    public async Task HostPathOnBeaconsFrontChannelSignOut_FailsStartup_PointingAtTheFrontChannelSettings()
    {
        var start = () => StartAsync(
            Beacon(frontChannelLogout: true),
            x => AddHostSignIn(x, y => y.RemoteSignOutPath = "/beacon/signout-oidc"));

        var failure = await start.Should().ThrowAsync<InvalidOperationException>();
        failure.WithMessage("*/beacon/signout-oidc*FrontChannelLogoutPath*EnableFrontChannelLogout*");
        failure.Which.Message.Should().NotContain(":CallbackPath");
    }

    [Test]
    public async Task HostPathOnBeaconsFrontChannelSignOut_WhileItIsOff_Starts()
    {
        await using var host = await StartAsync(
            Beacon(),
            x => AddHostSignIn(x, y => y.RemoteSignOutPath = "/beacon/signout-oidc"));

        host.App.Should().NotBeNull();
    }

    [Test]
    public async Task HostPathOnBeaconsSignedOutCallback_FailsStartup_SayingItIsFixed()
    {
        var start = () => StartAsync(
            Beacon(),
            x => AddHostSignIn(x, y => y.SignedOutCallbackPath = "/Beacon/Signout-Callback-Oidc"));

        (await start.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*signed-out callback path is fixed*");
    }

    [Test]
    public async Task HostSchemeThatCannotBeBuiltAtStartup_IsSkippedWithAWarning_AndLeftToItsFirstUse()
    {
        var builds = 0;

        await using var host = await StartAsync(Beacon(), x => AddHostSignIn(x, _ =>
        {
            builds++;
            if (builds == 1)
            {
                throw new InvalidOperationException("not ready yet");
            }
        }));

        host.Logs.Should().ContainSingle(x => x.Level == LogLevel.Warning && x.Message.Contains(HostScheme))
            .Which.Message.Should().NotContain("not ready yet");
        var options = host.App.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(HostScheme);
        options.ClientId.Should().Be("host-client", "the check built its own copy, so the handler's options were not cached as failed");
    }

    [Test]
    public async Task WithSingleSignOnOff_NoCheckRuns()
    {
        await using var host = await StartAsync(Beacon(enabled: false, callbackPath: "/signin-oidc"), x => AddHostSignIn(x));

        host.App.Should().NotBeNull();
    }

    private static async Task<TestHost> StartAsync(IConfiguration beacon, Action<IServiceCollection> addHost)
    {
        var logs = new List<(LogLevel Level, string Message)>();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ListLoggerProvider(logs));
        builder.Services.AddDataProtection();
        builder.Services.AddAuthentication().AddCookie(CookieAuthenticationDefaults.AuthenticationScheme);
        addHost(builder.Services);
        builder.Services.AddBeaconOidcAuthentication(beacon);
        var app = builder.Build();
        app.UseAuthentication();
        try
        {
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        return new TestHost(app, logs);
    }

    private static void AddHostSignIn(IServiceCollection services, Action<OpenIdConnectOptions>? configure = null)
    {
        services.AddAuthentication()
            .AddCookie("HostCookies")
            .AddOpenIdConnect(x =>
            {
                configure?.Invoke(x);
                x.Authority = "https://host-idp.example.test/";
                x.ClientId = "host-client";
                x.SignInScheme = "HostCookies";
            });
    }

    private static IConfiguration Beacon(bool enabled = true, string? callbackPath = null, bool frontChannelLogout = false)
    {
        var values = new Dictionary<string, string?>
        {
            ["Beacon:Authentication:Oidc:Enabled"] = enabled.ToString(),
            ["Beacon:Authentication:Oidc:Authority"] = "https://login.example.test/",
            ["Beacon:Authentication:Oidc:ClientId"] = "beacon-client",
            ["Beacon:Authentication:Oidc:ClientSecret"] = "unused-test-value",
            ["Beacon:Authentication:Oidc:AllowedTenants:0"] = "tenant-1",
            ["Beacon:Authentication:Oidc:EnableFrontChannelLogout"] = frontChannelLogout.ToString()
        };

        // A key with a null value would replace the default path with null.
        if (callbackPath != null)
        {
            values["Beacon:Authentication:Oidc:CallbackPath"] = callbackPath;
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }

    private sealed class TestHost(WebApplication app, List<(LogLevel Level, string Message)> logs) : IAsyncDisposable
    {
        public WebApplication App { get; } = app;

        public List<(LogLevel Level, string Message)> Logs { get; } = logs;

        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private sealed class ListLoggerProvider(List<(LogLevel Level, string Message)> logs) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ListLogger(logs);

        public void Dispose()
        {
        }
    }

    private sealed class ListLogger(List<(LogLevel Level, string Message)> logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (logs)
            {
                logs.Add((logLevel, formatter(state, exception)));
            }
        }
    }
}
