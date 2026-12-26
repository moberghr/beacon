using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Beacon.Api.Authentication;
using Beacon.Core;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.ChangeApprovals;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Mcp;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.HostUsers;

/// <summary>
/// The resolver in the request pipeline of a host that signs people in with a scheme of its own: whom it asks about, what
/// a refusal and a failure answer, what the request goes on with, and what startup refuses.
/// </summary>
[TestFixture]
public class HostUserResolverPipelineTests
{
    [Test]
    public async Task ASessionTheHostAllows_GoesOn_WithTheStoredRolesInPlaceOfItsOwn()
    {
        await using var host = await TestHost.StartAsync();

        var response = await host.GetAsync("/beacon/api/roles", "ada", "Admin");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("Viewer", "the host's own Admin role claim opens nothing");
        host.Users.Should().ContainSingle().Which.ExternalId.Should().Be("ada");
    }

    [Test]
    public async Task ASessionTheHostRefuses_Gets403_AndStillReachesAnonymousEndpointsAsNobody()
    {
        await using var host = await TestHost.StartAsync();
        host.Resolver.Answer = _ => null;

        var api = await host.GetAsync("/beacon/api/roles", "ada");
        var page = await host.GetAsync("/beacon/projects", "ada");
        var anonymous = await host.GetAsync("/beacon/api/anonymous", "ada");

        api.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        api.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        page.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a login redirect would come straight back");
        (await anonymous.Content.ReadAsStringAsync()).Should().Be("signed in: False");
        host.Users.Should().BeEmpty();
    }

    [Test]
    public async Task AResolverThatThrows_RefusesTheRequest_ChangesNothing_AndIsAskedAgain()
    {
        await using var host = await TestHost.StartAsync();
        host.Resolver.Answer = _ => throw new InvalidOperationException("secret-server is down");

        var failed = await host.GetAsync("/beacon/api/roles", "ada");
        var body = await failed.Content.ReadAsStringAsync();
        host.Resolver.Answer = TestResolver.Viewer;
        var recovered = await host.GetAsync("/beacon/api/roles", "ada");

        failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        body.Should().NotContain("secret-server");
        host.Log.Entries.Should().Contain(x => x.EventId.Id == 7126 && x.Level == LogLevel.Error);
        host.Log.Entries.Should().NotContain(x => x.FullText.Contains("secret-server", StringComparison.Ordinal));
        recovered.StatusCode.Should().Be(HttpStatusCode.OK, "a failure is never kept");
    }

    [Test]
    public async Task AnAnswer_IsKept_PerPerson()
    {
        await using var host = await TestHost.StartAsync();

        await host.GetAsync("/beacon/api/roles", "ada");
        await host.GetAsync("/beacon/api/roles", "ada");
        await host.GetAsync("/beacon/api/roles", "ben");

        host.Resolver.Asked.Should().Equal("ada", "ben");
    }

    [Test]
    public async Task ParallelFirstRequests_AreResolvedOnce()
    {
        await using var host = await TestHost.StartAsync();
        host.Resolver.Delay = TimeSpan.FromMilliseconds(100);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => host.GetAsync("/beacon/api/roles", "ada")));

        responses.Should().OnlyContain(x => x.StatusCode == HttpStatusCode.OK);
        host.Resolver.Asked.Should().Equal("ada");
        host.Users.Should().ContainSingle();
    }

    [Test]
    public async Task WithoutACache_EveryRequestAsks()
    {
        await using var host = await TestHost.StartAsync(x => x.CacheDuration = TimeSpan.Zero);

        await host.GetAsync("/beacon/api/roles", "ada");
        await host.GetAsync("/beacon/api/roles", "ada");

        host.Resolver.Asked.Should().Equal("ada", "ada");
    }

    [Test]
    public async Task HostRoutes_AndSignedOutRequests_AskNothing()
    {
        await using var host = await TestHost.StartAsync();

        var hostRoute = await host.GetAsync("/reports", "ada", "Admin");
        await host.GetAsync("/beacon/api/anonymous", null);

        (await hostRoute.Content.ReadAsStringAsync()).Should().Be("Admin", "the host's own routes keep the host's principal");
        host.Resolver.Asked.Should().BeEmpty();
    }

    [Test]
    public async Task AnApiKey_IsNeverAskedAbout()
    {
        await using var host = await TestHost.StartAsync();

        var response = await host.GetAsync("/beacon/api/anonymous", "ada", bearer: "sk-sem_unknown");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a refused key is answered by Beacon's own step");
        host.Resolver.Asked.Should().BeEmpty();
    }

    [Test]
    public async Task AHostSchemeNamedLikeBeacons_IsStillAsked()
    {
        await using var host = await TestHost.StartAsync(scheme: "Bearer");

        await host.GetAsync("/beacon/api/roles", "ada");

        host.Resolver.Asked.Should().Equal("ada");
    }

    [Test]
    public async Task ASessionOfANamedHostScheme_IsAskedAbout_AndRefusedLikeAnyOther()
    {
        await using var host = await TestHost.StartAsync(namedOnly: true);

        var allowed = await host.GetAsync("/beacon/api/roles", "ada", "Admin");
        host.Resolver.Answer = _ => null;
        var refused = await host.GetAsync("/beacon/api/roles", "ben");

        (await allowed.Content.ReadAsStringAsync()).Should().Be("Viewer", "the stored roles replace the session's own");
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Resolver.Asked.Should().Equal("ada", "ben");
    }

    [Test]
    public async Task ASessionCarryingAScopedCallersClaims_IsRefused_WithoutAsking()
    {
        await using var host = await TestHost.StartAsync();

        var response = await host.GetAsync("/beacon/api/roles", "ada", authMethod: McpCallerClaimTypes.ApiKeyAuthMethod);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Resolver.Asked.Should().BeEmpty();
    }

    [TestCase(false, true, "HostOwnsSignIn")]
    [TestCase(true, false, "HostOwnsSignIn")]
    public async Task Startup_Fails_WhereTheHostDoesNotOwnSignIn(bool userManagement, bool hostOwnsSignIn, string message)
    {
        var act = () => TestHost.StartAsync(userManagement: userManagement, hostOwnsSignIn: hostOwnsSignIn);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{message}*");
    }

    [Test]
    public async Task Startup_Fails_WithoutBeaconsAuthenticationStep_InTheGateway_AndForAResolverRegisteredAnotherWay()
    {
        var noStep = () => TestHost.StartAsync(useBeaconAuthentication: false);
        var gateway = () => TestHost.StartAsync(services: x => x.AddSingleton<McpGatewayDeployment>());
        var byHand = () => TestHost.StartAsync(services: x => x.RemoveAll<HostUserResolverRegistration>());

        await noStep.Should().ThrowAsync<InvalidOperationException>().WithMessage("*UseBeaconAuthentication*");
        await gateway.Should().ThrowAsync<InvalidOperationException>().WithMessage("*gateway*");
        await byHand.Should().ThrowAsync<InvalidOperationException>().WithMessage("*AddHostUserResolver*");
    }

    [TestCase(true, true, 1)]
    [TestCase(true, false, 0)]
    [TestCase(false, true, 0)]
    public async Task Startup_Warns_WhenTheAdminRoleCannotBeGiven(bool allowAdmin, bool reviewed, int expected)
    {
        await using var host = await TestHost.StartAsync(x => x.AllowAdminRole = allowAdmin, reviewAdminGrants: reviewed);

        host.Log.Entries.Count(x => x.EventId.Id == 9135 && x.Level == LogLevel.Warning).Should().Be(expected);
    }

    [Test]
    public void Registration_RefusesASecondResolver_AndACacheOutOfBounds()
    {
        var builder = new BeaconBuilder(new ServiceCollection(), new ConfigurationBuilder().Build());
        builder.AddHostUserResolver<TestResolver>();

        var second = () => builder.AddHostUserResolver<TestResolver>();
        var tooLong = () => new HostUserResolverOptions { CacheDuration = TimeSpan.FromMinutes(16) }.Validate();
        var negative = () => new HostUserResolverOptions { CacheDuration = TimeSpan.FromSeconds(-1) }.Validate();

        second.Should().Throw<InvalidOperationException>().WithMessage("*once*");
        tooLong.Should().Throw<InvalidOperationException>().WithMessage("*CacheDuration*");
        negative.Should().Throw<InvalidOperationException>();
    }

    private sealed class TestResolver : IBeaconHostUserResolver
    {
        public Func<string, BeaconHostUser?> Answer { get; set; } = Viewer;

        public TimeSpan Delay { get; set; }

        public List<string> Asked { get; } = [];

        public static BeaconHostUser? Viewer(string id) => new(id, $"user-{id}", null, null, ["Viewer"]);

        public async Task<BeaconHostUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
        {
            var id = principal.FindFirstValue(ClaimTypes.NameIdentifier)!;
            lock (Asked)
            {
                Asked.Add(id);
            }

            await Task.Delay(Delay, cancellationToken);

            return Answer(id);
        }
    }

    /// <summary>The host's own sign-in: the user, role and auth_method a test names in headers.</summary>
    private sealed class HeaderSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var user = Request.Headers["X-User"].ToString();
            if (user.Length == 0)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, user), new(ClaimTypes.Name, user) };
            claims.AddRange(Request.Headers["X-Role"].Select(x => new Claim(ClaimTypes.Role, x!)));
            claims.AddRange(Request.Headers["X-Auth-Method"].Select(x => new Claim(McpCallerClaimTypes.AuthMethod, x!)));

            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }

    private sealed class TestHost(WebApplication app, TestResolver resolver, List<BeaconUser> users, LogRecorder log) : IAsyncDisposable
    {
        private readonly HttpClient _client = app.GetTestClient();

        public TestResolver Resolver { get; } = resolver;

        public List<BeaconUser> Users { get; } = users;

        public LogRecorder Log { get; } = log;

        public static async Task<TestHost> StartAsync(
            Action<HostUserResolverOptions>? configure = null,
            string scheme = "HostSession",
            bool userManagement = true,
            bool hostOwnsSignIn = true,
            bool useBeaconAuthentication = true,
            bool reviewAdminGrants = false,
            bool namedOnly = false,
            Action<IServiceCollection>? services = null)
        {
            var configuration = new BeaconConfiguration();
            configuration.UserManagement.Enabled = userManagement;
            configuration.UserManagement.HostOwnsSignIn = hostOwnsSignIn;
            configuration.ApprovalWorkflow.Enabled = reviewAdminGrants;
            configuration.ApprovalWorkflow.CoversAdminRoleGrants = reviewAdminGrants;
            var log = new LogRecorder();
            var users = new List<BeaconUser>();
            var resolver = new TestResolver();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(log.For<HostUserResolverMiddleware>());
            builder.Services.AddSingleton(log.For<HostUserResolverStartupCheck>());
            builder.Services.AddOptions<AuthenticationPathOptions>();
            builder.Services.AddSingleton<AuthenticationPathPrefixes>();
            builder.Services.AddSingleton(configuration);
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddMemoryCache();
            builder.Services.AddSingleton(Factory(users));
            builder.Services.AddSingleton(new Mock<IRoleService>().Object);
            builder.Services.AddSingleton(new Mock<IApiKeyService>().Object);
            builder.Services.AddSingleton<ISecurityAuditRecorder>(new RecordingSecurityAudit());
            builder.Services.AddSingleton(RecordingSecurityAudit.Accessor(BeaconActor.Nobody));
            builder.Services.AddScoped<AdminRoleGrantApproval>();
            builder.Services.AddAuthentication(scheme).AddScheme<AuthenticationSchemeOptions, HeaderSignIn>(scheme, null);
            if (namedOnly)
            {
                // No default scheme reads the session: only Beacon does, by the name the host gives it.
                configuration.Authentication.HostSchemes = [scheme];
                builder.Services.Configure<Microsoft.AspNetCore.Authentication.AuthenticationOptions>(x => x.DefaultScheme = null);
                builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, HeaderSignIn>("Unnamed", null);
            }

            builder.Services.AddAuthorization();
            builder.Services.AddTransient<IStartupFilter, HostUserResolverStartupCheck>();
            new BeaconBuilder(builder.Services, builder.Configuration).AddHostUserResolver<TestResolver>(configure);
            builder.Services.Replace(ServiceDescriptor.Singleton<IBeaconHostUserResolver>(resolver));
            services?.Invoke(builder.Services);

            var app = builder.Build();
            app.UseRouting();
            if (useBeaconAuthentication)
            {
                app.UseBeaconAuthentication();
            }

            app.UseAuthorization();
            app.MapGet("/beacon/api/roles", Roles).RequireAuthorization();
            app.MapGet("/beacon/api/anonymous", (HttpContext context) => $"signed in: {context.User.Identity?.IsAuthenticated == true}")
                .AllowAnonymous();
            app.MapGet("/beacon/{**page}", () => "spa").RequireAuthorization();
            app.MapGet("/reports", Roles).RequireAuthorization();
            try
            {
                await app.StartAsync();
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }

            return new TestHost(app, resolver, users, log);
        }

        public async Task<HttpResponseMessage> GetAsync(string path, string? user, string? role = null, string? authMethod = null, string? bearer = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            Add(request, "X-User", user);
            Add(request, "X-Role", role);
            Add(request, "X-Auth-Method", authMethod);
            Add(request, "Authorization", bearer == null ? null : $"Bearer {bearer}");

            return await _client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await app.DisposeAsync();
        }

        private static string Roles(HttpContext context)
        {
            return string.Join(",", context.User.FindAll(ClaimTypes.Role).Select(x => x.Value));
        }

        private static void Add(HttpRequestMessage request, string name, string? value)
        {
            if (value != null)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        // A created user joins the list at the save, as a commit makes it visible to the next request.
        private static IDbContextFactory<BeaconContext> Factory(List<BeaconUser> users)
        {
            BeaconRole[] roles = [new() { Id = 1, Name = "Viewer", Level = 1, IsSystemRole = true }];
            var saved = new List<object>();
            var offline = new SqlCapture();
            var sets = new Dictionary<Type, object>
            {
                [typeof(BeaconUser)] = RecordingBeaconContext.MemorySet(users, saved),
                [typeof(BeaconRole)] = RecordingBeaconContext.MemorySet(roles.ToList(), saved),
                [typeof(ProjectMember)] = RecordingBeaconContext.MemorySet(new List<ProjectMember>(), saved)
            };
            var factory = new Mock<IDbContextFactory<BeaconContext>>();
            factory
                .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new RecordingBeaconContext(sets, saved, offline, () => Commit(users, saved, roles)));

            return factory.Object;
        }

        private static void Commit(List<BeaconUser> users, List<object> saved, BeaconRole[] roles)
        {
            foreach (var user in saved.OfType<BeaconUser>().Where(x => !users.Contains(x)).ToList())
            {
                user.Id = users.Count + 1;
                foreach (var row in user.UserRoles)
                {
                    row.Role = roles.Single(x => x.Id == row.RoleId);
                }

                users.Add(user);
            }
        }
    }
}
