using System.Net;
using System.Security.Claims;
using Beacon.Api;
using Beacon.Api.Endpoints;
using Beacon.Api.Hubs;
using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using FluentAssertions;
using Warp.Core.Handlers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// The realtime hub admits a signed-in caller with read permission (Viewer or above, or an Admin), or one holding a
/// functional permission whose pages refresh from hub events (Approver, MigrationOperator); holders of other functional
/// permissions only, and callers with no role, get 403 at the negotiate request, and <c>/auth/me</c> tells them realtime
/// is off so the shell never tries. A host with neither authorization nor user management on admits every signed-in
/// caller.
/// </summary>
[TestFixture]
public class BeaconHubAccessTests
{
    private const string NegotiatePath = "/beacon/api/hub/negotiate?negotiateVersion=1";

    [TestCase(true, new string[0], true)]
    [TestCase(false, new[] { BeaconPermissions.Approver }, true)]
    [TestCase(false, new[] { BeaconPermissions.MigrationOperator }, true)]
    [TestCase(false, new[] { BeaconPermissions.UserAdmin }, false)]
    [TestCase(false, new[] { BeaconPermissions.Auditor, BeaconPermissions.SecurityAdmin, BeaconPermissions.DataSourceAdmin }, false)]
    [TestCase(false, new string[0], false)]
    public async Task TheHub_AdmitsReadersAndThePermissionsWhosePagesUseIt(bool canRead, string[] permissions, bool admitted)
    {
        var httpContext = Context(canRead, permissions, enforced: true);

        var allows = await BeaconHubAccess.AllowsAsync(httpContext);

        allows.Should().Be(admitted);
    }

    [Test]
    public async Task AFunctionalPermissionTheProviderVetoes_DoesNotAdmit()
    {
        var httpContext = Context(canRead: false, [BeaconPermissions.Approver], enforced: true, providerAllowsPermissions: false);

        var allows = await BeaconHubAccess.AllowsAsync(httpContext);

        allows.Should().BeFalse();
    }

    [Test]
    public async Task AHostWithoutAuthorizationOrUserManagement_AdmitsEverySignedInCaller()
    {
        var httpContext = Context(canRead: false, [], enforced: false);

        var allows = await BeaconHubAccess.AllowsAsync(httpContext);

        allows.Should().BeTrue();
    }

    // Authorization on without Beacon user management (a host's own provider) is enforced like user management.
    [TestCase(true, new string[0], true)]
    [TestCase(false, new[] { BeaconPermissions.Approver }, true)]
    [TestCase(false, new[] { BeaconPermissions.UserAdmin }, false)]
    [TestCase(false, new string[0], false)]
    public async Task WithAuthorizationOnly_TheHubAdmitsReadersAndThePermissionsWhosePagesUseIt(bool canRead, string[] permissions, bool admitted)
    {
        var httpContext = Context(canRead, permissions, enforced: false, authorizationOnly: true);

        var allows = await BeaconHubAccess.AllowsAsync(httpContext);

        allows.Should().Be(admitted);
    }

    [TestCase(true, new string[0], true)]
    [TestCase(false, new[] { BeaconPermissions.Approver }, true)]
    [TestCase(false, new[] { BeaconPermissions.UserAdmin }, false)]
    public async Task AuthMe_ReportsRealtimeOnlyToCallersTheHubAdmits(bool canRead, string[] permissions, bool realtime)
    {
        var httpContext = Context(canRead, permissions, enforced: true);
        var userContext = new Mock<IBeaconUserContext>();
        userContext.SetupGet(x => x.IsAuthenticated).Returns(true);

        var response = await AuthEndpoints.GetCurrentUser(userContext.Object, httpContext, new BeaconApiOptions { Realtime = true });

        response.RealtimeEnabled.Should().Be(realtime);
    }

    [TestCase("viewer", HttpStatusCode.OK)]
    [TestCase("approver", HttpStatusCode.OK)]
    [TestCase("user-admin", HttpStatusCode.Forbidden)]
    [TestCase("no-role", HttpStatusCode.Forbidden)]
    public async Task TheNegotiateRequest_IsRefusedToACallerTheHubDoesNotAdmit(string caller, HttpStatusCode expected)
    {
        await using var app = await StartHubHostAsync(caller);
        var client = app.GetTestClient();
        var signIn = await client.GetAsync("/test/sign-in");
        var cookie = signIn.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("Beacon.Auth=", StringComparison.Ordinal)).Split(';')[0];

        using var request = new HttpRequestMessage(HttpMethod.Post, NegotiatePath);
        request.Headers.Add("Cookie", cookie);
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(expected);
    }

    // Served imported documents only: no event of a project reaches it, on a host that admits everyone too, and /auth/me
    // answers it like a signed-out visitor.
    [Test]
    public async Task ACallerServedDocumentsOnly_IsNeverAdmitted_AndIsToldNothing(
        [Values("SignedIn", "Public", "unknown")] string audience,
        [Values] bool enforced)
    {
        var httpContext = Context(canRead: true, [BeaconPermissions.Approver], enforced);
        ((ClaimsIdentity)httpContext.User.Identity!).AddClaim(new Claim(Beacon.Core.Mcp.McpCallerClaimTypes.MaxDocumentAudience, audience));
        var userContext = new Mock<IBeaconUserContext>();
        userContext.SetupGet(x => x.IsAuthenticated).Returns(true);
        var anonymous = await AuthEndpoints.GetCurrentUser(Mock.Of<IBeaconUserContext>(), Context(canRead: false, [], enforced), new BeaconApiOptions { Realtime = true });

        var allows = await BeaconHubAccess.AllowsAsync(httpContext);
        var me = await AuthEndpoints.GetCurrentUser(userContext.Object, httpContext, new BeaconApiOptions { Realtime = true });

        allows.Should().BeFalse();
        me.Should().BeEquivalentTo(anonymous);
    }

    // A host's own audience resolver may be the narrower one; the credential alone does not decide.
    [Test]
    public async Task ACallerTheAudienceResolverLimits_IsNeverAdmitted_AndIsToldNothing(
        [Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience,
        [Values] bool enforced)
    {
        var httpContext = Context(canRead: true, [BeaconPermissions.Approver], enforced, audiences: TestAudiences.Of(audience));
        var userContext = new Mock<IBeaconUserContext>();
        userContext.SetupGet(x => x.IsAuthenticated).Returns(true);

        (await BeaconHubAccess.AllowsAsync(httpContext)).Should().BeFalse();
        (await AuthEndpoints.GetCurrentUser(userContext.Object, httpContext, new BeaconApiOptions { Realtime = true })).IsAuthenticated.Should().BeFalse();
    }

    [Test]
    public async Task TheHubsRefusalOfACallerServedDocumentsOnly_IsRecorded_AndNoOtherIs()
    {
        var audit = new RecordingSecurityAudit();
        var limited = Context(canRead: true, [], enforced: true, audiences: TestAudiences.Of(DocumentAudience.Public), audit: audit);
        var userContext = new Mock<IBeaconUserContext>();
        userContext.SetupGet(x => x.IsAuthenticated).Returns(true);

        await AuthEndpoints.GetCurrentUser(userContext.Object, limited, new BeaconApiOptions { Realtime = true });
        (await IsAdmittedAsync(Context(canRead: false, [], enforced: true, audit: audit))).Should().BeFalse();
        (await IsAdmittedAsync(Context(canRead: true, [], enforced: true, audit: audit))).Should().BeTrue();
        audit.Events.Should().BeEmpty();

        (await IsAdmittedAsync(limited)).Should().BeFalse();
        audit.Single().Action.Should().Be(SecurityAuditActions.DocumentAudienceRefused);
    }

    [Test]
    public async Task TheHubsRefusal_RecordsTheCredentialsAudience_WhenTheResolverIsWider()
    {
        var audit = new RecordingSecurityAudit();
        var limited = Context(canRead: true, [], enforced: true, audiences: TestAudiences.Project, audit: audit);
        ((ClaimsIdentity)limited.User.Identity!).AddClaim(new Claim(Beacon.Core.Mcp.McpCallerClaimTypes.MaxDocumentAudience, "Public"));

        (await IsAdmittedAsync(limited)).Should().BeFalse();

        audit.Single().DetailsJson.Should().Contain("\"maxDocumentAudience\":\"Public\"");
    }

    // The policy the hub's route requires, evaluated as at its negotiate request.
    private static async Task<bool> IsAdmittedAsync(HttpContext httpContext)
    {
        await using var services = new ServiceCollection().AddLogging().AddAuthorization().BuildServiceProvider();
        var result = await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(httpContext.User, httpContext, BeaconApiEndpoints.HubAccessPolicy);

        return result.Succeeded;
    }

    private static DefaultHttpContext Context(
        bool canRead,
        string[] permissions,
        bool enforced,
        bool providerAllowsPermissions = true,
        bool authorizationOnly = false,
        IDocumentAudienceResolver? audiences = null,
        RecordingSecurityAudit? audit = null)
    {
        var configuration = new BeaconConfiguration();
        configuration.UserManagement.Enabled = enforced;
        configuration.Authorization.Enabled = authorizationOnly;
        var authorization = new Mock<IBeaconAuthorizationProvider>();
        authorization.Setup(x => x.HasReadPermissionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(canRead);
        authorization.Setup(x => x.AllowsFunctionalPermissionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(providerAllowsPermissions);

        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddSingleton(authorization.Object);
        services.AddSingleton(TestPermissions.Holding(permissions));
        if (audiences != null)
        {
            services.AddSingleton(audiences);
        }

        if (audit != null)
        {
            services.AddLogging();
            services.AddSingleton<ISecurityAuditRecorder>(audit);
            services.AddSingleton(TestProjectAccess.Actors());
            services.AddScoped<DocumentAudienceRefusals>();
        }

        return new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "ext-ana")], "Cookies"))
        };
    }

    // MapBeaconApi with realtime on over a test server, for a caller signed in with the Beacon.Auth cookie at
    // GET /test/sign-in who holds what <paramref name="caller"/> names now.
    private static async Task<WebApplication> StartHubHostAsync(string caller)
    {
        var configuration = new BeaconConfiguration();
        configuration.UserManagement.Enabled = true;
        var authorization = new Mock<IBeaconAuthorizationProvider>();
        authorization.Setup(x => x.HasReadPermissionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(caller == "viewer");
        authorization.Setup(x => x.AllowsFunctionalPermissionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var permissions = caller switch
        {
            "approver" => TestPermissions.Holding(BeaconPermissions.Approver),
            "user-admin" => TestPermissions.Holding(BeaconPermissions.UserAdmin),
            _ => TestPermissions.None
        };

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(configuration);
        builder.Services.AddSingleton(new BeaconApiOptions { Realtime = true });
        builder.Services.AddSignalR();
        builder.Services.AddSingleton(Options.Create(new MigrationOptions()));
        builder.Services.AddSingleton(Mock.Of<IMediator>());
        builder.Services.AddSingleton(authorization.Object);
        builder.Services.AddSingleton(permissions);
        builder.Services.AddSingleton(Mock.Of<IBeaconUserContext>());
        builder.Services.AddSingleton(Mock.Of<IActorUserResolver>());
        builder.Services.AddSingleton(Mock.Of<IDbContextFactory<BeaconContext>>());
        builder.Services.AddAntiforgery();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddBeaconApiAuthorization();
        builder.Services.AddWebRequestPrincipal();
        builder.Services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(x =>
            {
                x.Cookie.Name = "Beacon.Auth";
                x.Events.OnRedirectToAccessDenied = y =>
                {
                    y.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
                x.Events.OnRedirectToLogin = y =>
                {
                    y.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
            });

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/test/sign-in", async (HttpContext context) =>
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "ext-ana"), new Claim(ClaimTypes.Name, "ana")],
                CookieAuthenticationDefaults.AuthenticationScheme));
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        });
        app.MapBeaconApi();
        await app.StartAsync();

        return app;
    }
}
