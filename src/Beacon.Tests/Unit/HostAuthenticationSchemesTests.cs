using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Beacon.Api;
using Beacon.Api.Authentication;
using Beacon.Api.Endpoints;
using Beacon.Core;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Mcp;
using Beacon.Core.Services;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Warp.Core.Handlers;

namespace Beacon.Tests.Unit;

/// <summary>
/// <c>Authentication.HostSchemes</c>: the host's own sign-in schemes Beacon authenticates on its routes, on a host whose
/// default scheme reads nothing and whose default challenge redirects to the host's sign-in page, with Beacon's real API
/// mapping (the hub included). Unset, the host's session reaches neither the API nor the hub; set, it does, after Beacon's
/// own cookie, never beside a bearer header, never on a host route and never as a scoped caller.
/// </summary>
[TestFixture]
public class HostAuthenticationSchemesTests
{
    private const string AppSession = "AppSession";
    private const string PartnerSession = "PartnerSession";
    private const string HostApi = "HostApi";
    private const string ReadKey = "sk-sem_host-schemes-read-key";
    private const string WhoAmI = "/beacon/api/test/whoami";
    private const string Negotiate = BeaconApiEndpoints.HubPath + "/negotiate?negotiateVersion=1";

    [Test]
    public async Task Unset_TheHostsSessionReachesNeitherTheApiNorTheHub()
    {
        await using var app = await StartAsync([]);
        var cookie = await SignInAsync(app, AppSession);

        var api = await SendAsync(app, WhoAmI, cookie);
        var hub = await SendAsync(app, Negotiate, cookie);

        api.StatusCode.Should().Be(HttpStatusCode.Redirect, "the host's default challenge answers, as before");
        api.Headers.Location!.OriginalString.Should().Contain("/account/login");
        hub.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        HubSchemes(app).Should().Equal(CookieAuthenticationDefaults.AuthenticationScheme);
        (await SchemeNamesAsync(app)).Should().NotContain(BeaconAuthenticationDefaults.SessionScheme);
    }

    [Test]
    public async Task Unset_BeaconsOwnSessionReachesTheApiAndTheHub()
    {
        await using var app = await StartAsync([]);
        var cookie = await SignInAsync(app, CookieAuthenticationDefaults.AuthenticationScheme);

        (await UserAsync(app, cookie)).Should().Be("user-of-Cookies");
        (await SendAsync(app, Negotiate, cookie)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Test]
    public async Task ANamedScheme_SignsTheHostsUserInToTheApiAndTheHub()
    {
        await using var app = await StartAsync([AppSession]);
        var cookie = await SignInAsync(app, AppSession);

        (await UserAsync(app, cookie)).Should().Be("user-of-AppSession");
        (await SendAsync(app, Negotiate, cookie)).StatusCode.Should().Be(HttpStatusCode.OK);
        HubSchemes(app).Should().Equal(BeaconAuthenticationDefaults.SessionScheme);
    }

    [Test]
    public async Task ASchemeTheHostDoesNotName_IsNotAuthenticated()
    {
        await using var app = await StartAsync([AppSession]);
        var cookie = await SignInAsync(app, PartnerSession);

        (await SendAsync(app, WhoAmI, cookie)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendAsync(app, Negotiate, cookie)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task TheNamedSchemes_AreAskedInTheirOrder()
    {
        await using var app = await StartAsync([PartnerSession, AppSession]);
        var cookies = $"{await SignInAsync(app, AppSession)}; {await SignInAsync(app, PartnerSession)}";

        (await UserAsync(app, cookies)).Should().Be("user-of-PartnerSession");
    }

    [Test]
    public async Task BeaconsOwnSession_ComesBeforeTheHosts_AndTheTwoAreNeverMerged()
    {
        await using var app = await StartAsync([AppSession]);
        var cookies = $"{await SignInAsync(app, AppSession)}; {await SignInAsync(app, CookieAuthenticationDefaults.AuthenticationScheme)}";

        (await UserAsync(app, cookies)).Should().Be("user-of-Cookies");
        (await UserAsync(app, cookies, "/beacon/api/hub/probe")).Should().Be("user-of-Cookies");
    }

    [Test]
    public async Task WithoutBeaconsCookieScheme_TheHostsOnlySchemeIsReadAndStaysItsDefault()
    {
        await using var app = await StartAsync([AppSession], beaconCookie: false, onlyScheme: true);
        var cookie = await SignInAsync(app, AppSession);
        var schemes = app.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        (await UserAsync(app, cookie)).Should().Be("user-of-AppSession");
        (await SendAsync(app, Negotiate, cookie)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await schemes.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be(AppSession);
    }

    [Test]
    public async Task AnApiKeyBesideTheHostsSession_ActsAsTheKey_WithItsScope()
    {
        await using var app = await StartAsync([AppSession]);
        var cookie = await SignInAsync(app, AppSession);

        var response = await SendAsync(app, WhoAmI, cookie, ReadKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var caller = await response.Content.ReadFromJsonAsync<JsonElement>();
        caller.GetProperty("type").GetString().Should().Be(McpCallerClaimTypes.ApiKeyAuthenticationType);
        caller.GetProperty("scope").GetString().Should().Be("Read");
        caller.GetProperty("identities").GetInt32().Should().Be(1);
    }

    [TestCase("sk-sem_unknown-key")]
    [TestCase("a-token-beacon-does-not-read")]
    public async Task ABearerCredentialBeaconDoesNotAccept_NeverFallsBackToTheHostsSession(string bearer)
    {
        await using var app = await StartAsync([AppSession]);
        var cookie = await SignInAsync(app, AppSession);

        (await SendAsync(app, WhoAmI, cookie, bearer)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [TestCase(ReadKey)]
    [TestCase("a-token-beacon-does-not-read")]
    public async Task TheHub_RefusesABearerCredential_AlsoBesideTheHostsSession(string bearer)
    {
        await using var app = await StartAsync([AppSession]);
        var cookie = await SignInAsync(app, AppSession);

        var response = await SendAsync(app, Negotiate, cookie, bearer);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    [Test]
    public async Task AHostPrincipalWithTheMarksOfAnApiKey_IsIgnored()
    {
        await using var app = await StartAsync([AppSession]);
        var cookie = await SignInAsync(app, AppSession, scoped: true);

        (await SendAsync(app, WhoAmI, cookie)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendAsync(app, Negotiate, cookie)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task AHostRoute_KeepsTheHostsOwnAuthentication()
    {
        await using var app = await StartAsync([AppSession]);
        var cookie = await SignInAsync(app, AppSession);

        var open = await SendAsync(app, "/reports", cookie);
        var guarded = await SendAsync(app, "/reports/guarded", cookie);
        var bySessionScheme = await SendAsync(app, "/reports/session", cookie);

        (await open.Content.ReadAsStringAsync()).Should().Be("anonymous", "Beacon asks the named schemes on its own routes only");
        guarded.StatusCode.Should().Be(HttpStatusCode.Redirect, "the host's challenge answers the host's route");
        guarded.Headers.Location!.OriginalString.Should().Contain("/account/login");
        bySessionScheme.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "Beacon's session scheme authenticates nothing outside its routes");
    }

    [Test]
    public async Task RefusedApiRequests_AreAnsweredWithBeaconsProblem_WhateverTheHostsChallengeIs()
    {
        await using var app = await StartAsync([AppSession]);
        var cookie = await SignInAsync(app, AppSession);

        var anonymous = await SendAsync(app, WhoAmI);
        var forbidden = await SendAsync(app, "/beacon/api/test/forbidden", cookie);
        var hub = await SendAsync(app, Negotiate);

        await AssertProblemAsync(anonymous, HttpStatusCode.Unauthorized);
        await AssertProblemAsync(forbidden, HttpStatusCode.Forbidden);
        await AssertProblemAsync(hub, HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task TheHostsOwnResultHandler_StillAnswersTheHostsRoutes()
    {
        await using var app = await StartAsync([AppSession], hostResultHandler: true);

        (await SendAsync(app, "/reports/guarded")).StatusCode.Should().Be((HttpStatusCode)418);
        (await SendAsync(app, WhoAmI)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task AHubConnectionOfTheHostsSession_ExpiresAtTheRevalidationInterval()
    {
        await using var app = await StartAsync([AppSession]);
        var cookie = await SignInAsync(app, AppSession);

        var hub = await (await SendAsync(app, "/beacon/api/hub/probe", cookie)).Content.ReadFromJsonAsync<JsonElement>();

        hub.GetProperty("expires").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow.AddMinutes(5), TimeSpan.FromMinutes(1));
    }

    [TestCase(AppSession, false)]
    [TestCase(CookieAuthenticationDefaults.AuthenticationScheme, true)]
    public async Task SignOutEverywhere_IsReportedForBeaconsOwnSessionOnly(string scheme, bool enabled)
    {
        // The same stored user either way: only the session's origin differs.
        await using var app = await StartAsync([AppSession], userManagement: true);
        var cookie = await SignInAsync(app, scheme);

        var response = await SendAsync(app, "/beacon/api/auth/me", cookie);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var me = await response.Content.ReadFromJsonAsync<JsonElement>();
        me.GetProperty("isAuthenticated").GetBoolean().Should().BeTrue();
        me.GetProperty("userId").GetString().Should().Be($"user-of-{scheme}");
        me.GetProperty("signOutEverywhereEnabled").GetBoolean().Should().Be(enabled);
    }

    [TestCase("", "*HostSchemes[0]*blank*")]
    [TestCase("Cookies", "*HostSchemes[0]*always authenticates first*")]
    [TestCase("Beacon", "*HostSchemes[0]*one of Beacon's own schemes*")]
    [TestCase("Beacon.ApiKey", "*HostSchemes[0]*one of Beacon's own schemes*")]
    [TestCase("Beacon.Bearer", "*HostSchemes[0]*one of Beacon's own schemes*")]
    [TestCase("Beacon.Session", "*HostSchemes[0]*one of Beacon's own schemes*")]
    [TestCase("Beacon.Oidc", "*HostSchemes[0]*one of Beacon's own schemes*")]
    [TestCase("Missing", "*HostSchemes[0]*'Missing'*not a registered*")]
    [TestCase("appsession", "*HostSchemes[0]*'appsession'*case-sensitive*")]
    public async Task ASchemeBeaconCannotUse_FailsStartup(string scheme, string message)
    {
        var start = () => StartAsync([scheme]);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage(message);
    }

    [Test]
    public async Task ASchemeListedTwice_FailsStartup()
    {
        var start = () => StartAsync([AppSession, AppSession]);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*HostSchemes[1]*second time*");
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        response.StatusCode.Should().Be(status);
        response.Headers.Location.Should().BeNull();
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetInt32().Should().Be((int)status);
    }

    private static async Task<string?> UserAsync(WebApplication app, string cookie, string path = WhoAmI)
    {
        var response = await SendAsync(app, path, cookie);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var caller = await response.Content.ReadFromJsonAsync<JsonElement>();
        caller.GetProperty("identities").GetInt32().Should().Be(1);

        return caller.GetProperty("id").GetString();
    }

    private static async Task<HttpResponseMessage> SendAsync(WebApplication app, string path, string? cookie = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(path == Negotiate ? HttpMethod.Post : HttpMethod.Get, path);
        if (cookie != null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (bearer != null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {bearer}");
        }

        return await app.GetTestClient().SendAsync(request);
    }

    private static async Task<string> SignInAsync(WebApplication app, string scheme, bool scoped = false)
    {
        var response = await app.GetTestClient().GetAsync($"/test/sign-in/{scheme}?scoped={scoped}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        return response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
    }

    private static string?[] HubSchemes(WebApplication app)
    {
        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(x => x.Endpoints)
            .First(x => x.Metadata.GetMetadata<HubMetadata>() != null)
            .Metadata
            .GetOrderedMetadata<IAuthorizeData>()
            .Select(x => x.AuthenticationSchemes)
            .Where(x => x != null)
            .ToArray();
    }

    private static async Task<IEnumerable<string>> SchemeNamesAsync(WebApplication app)
    {
        var schemes = await app.Services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();

        return schemes.Select(x => x.Name);
    }

    private static object Caller(HttpContext context)
    {
        return new
        {
            id = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
            type = context.User.Identity?.AuthenticationType,
            scope = context.User.FindFirst(McpCallerClaimTypes.Scope)?.Value,
            identities = context.User.Identities.Count(),
            expires = context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties?.ExpiresUtc
        };
    }

    private static async Task<WebApplication> StartAsync(
        string[] hostSchemes,
        bool beaconCookie = true,
        bool onlyScheme = false,
        bool hostResultHandler = false,
        bool userManagement = false)
    {
        // Neither authorization nor, unless a test asks for it, user management: the hub admits every signed-in caller.
        var configuration = new BeaconConfiguration();
        configuration.UserManagement.Enabled = userManagement;
        configuration.Authentication.HostSchemes = hostSchemes;

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(configuration);
        builder.Services.AddSingleton(new BeaconApiOptions { Realtime = true });
        builder.Services.AddSignalR();
        builder.Services.AddSingleton(Options.Create(new MigrationOptions()));
        builder.Services.AddSingleton(Options.Create(new SessionLifetimeOptions { RevalidateMinutes = 5 }));
        builder.Services.AddSingleton(Mock.Of<IMediator>());
        builder.Services.AddSingleton(Mock.Of<IBeaconAuthorizationProvider>());
        builder.Services.AddSingleton(TestPermissions.None);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<IBeaconUserContext, HttpContextUserContext>();
        builder.Services.AddSingleton(UserStore());
        builder.Services.AddSingleton(Mock.Of<IActorUserResolver>());
        builder.Services.AddSingleton(Mock.Of<IDbContextFactory<BeaconContext>>());
        builder.Services.AddSingleton(ApiKeys().Object);
        builder.Services.AddAntiforgery();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        if (hostResultHandler)
        {
            builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, TeapotResultHandler>();
        }

        if (beaconCookie)
        {
            builder.Services.AddBeaconCookieAuthentication("/beacon");
        }

        builder.Services.AddBeaconApiAuthorization();
        builder.Services.AddWebRequestPrincipal();

        var authentication = builder.Services.AddAuthentication();
        AddHostCookie(authentication, AppSession);
        if (!onlyScheme)
        {
            // The host's default reads nothing here, as a bearer scheme for its own API would; its challenge is a sign-in page.
            AddHostCookie(authentication, PartnerSession);
            AddHostCookie(authentication, HostApi);
            builder.Services.Configure<Microsoft.AspNetCore.Authentication.AuthenticationOptions>(x =>
            {
                x.DefaultAuthenticateScheme = HostApi;
                x.DefaultChallengeScheme = AppSession;
                x.DefaultForbidScheme = AppSession;
            });
        }

        var app = builder.Build();
        app.UseRouting();
        app.UseBeaconAuthentication();
        app.UseAuthorization();
        app.MapGet("/test/sign-in/{scheme}", async (HttpContext context, string scheme, bool scoped) =>
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, $"user-of-{scheme}") };
            if (scoped)
            {
                claims.Add(new Claim(McpCallerClaimTypes.AuthMethod, McpCallerClaimTypes.ApiKeyAuthMethod));
                claims.Add(new Claim(McpCallerClaimTypes.Scope, "Execute"));
            }

            await context.SignInAsync(scheme, new ClaimsPrincipal(new ClaimsIdentity(claims, scheme)));
        });
        app.MapGet(WhoAmI, Caller)
            .RequireAuthorization(BeaconApiEndpoints.AuthPolicyName);
        app.MapGet("/beacon/api/test/forbidden", () => "never")
            .RequireAuthorization(x => x.RequireAuthenticatedUser().RequireAssertion(_ => false));
        if (hostSchemes.Length > 0)
        {
            // What the hub's requests authenticate with, read back; and the same scheme named on a host route.
            var session = new AuthorizeAttribute { AuthenticationSchemes = BeaconAuthenticationDefaults.SessionScheme };
            app.MapGet("/beacon/api/hub/probe", Caller).RequireAuthorization(session);
            app.MapGet("/reports/session", () => "session").RequireAuthorization(session);
        }

        app.MapGet("/reports", (HttpContext context) => context.User.Identity?.IsAuthenticated == true ? "signed in" : "anonymous");
        app.MapGet("/reports/guarded", () => "guarded").RequireAuthorization();
        app.MapBeaconApi();

        try
        {
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        return app;
    }

    private static void AddHostCookie(AuthenticationBuilder authentication, string scheme)
    {
        authentication.AddCookie(scheme, x =>
        {
            x.Cookie.Name = $"Host.{scheme}";
            x.LoginPath = "/account/login";

            // Redirects API requests too; from .NET 10 the framework's own events answer those with a status.
            x.Events.OnRedirectToLogin = Redirect;
            x.Events.OnRedirectToAccessDenied = Redirect;
        });
    }

    private static Task Redirect(RedirectContext<CookieAuthenticationOptions> context)
    {
        context.Response.Redirect(context.RedirectUri);

        return Task.CompletedTask;
    }

    private static IUserSessionStore UserStore()
    {
        var store = new Mock<IUserSessionStore>();
        store
            .Setup(x => x.FindAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionUser { Id = 7, IsActive = true, SecurityStamp = "stamp" });

        return store.Object;
    }

    private static Mock<IApiKeyService> ApiKeys()
    {
        var apiKeys = new Mock<IApiKeyService>();
        apiKeys
            .Setup(x => x.ValidateApiKeyAsync(ReadKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiKeyCredential
            {
                Id = 3,
                UserId = 7,
                Name = "host-schemes",
                KeyHash = "hash",
                KeyPrefix = ReadKey[..12],
                Scopes = "[\"Read\"]",
                User = new BeaconUser { Id = 7, UserName = "ana", ExternalId = "ana", IsEnabled = true }
            });

        return apiKeys;
    }

    private sealed class TeapotResultHandler : IAuthorizationMiddlewareResultHandler
    {
        public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (authorizeResult.Succeeded)
            {
                return next(context);
            }

            context.Response.StatusCode = 418;
            return Task.CompletedTask;
        }
    }
}
