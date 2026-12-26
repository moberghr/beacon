using System.Security.Claims;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Beacon.Api.Authentication;
using Beacon.Core.Authentication;
using Beacon.Core.Authentication.Providers;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostData;
using Beacon.Core.Mcp;
using Beacon.Core.Models.UserManagement;
using Beacon.Core.Services;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// MCP callers from an OpenID Connect provider other than Entra (<c>Beacon:Mcp:Callers:Oidc</c>): which tokens are a
/// person's access token for this server, what such a caller gets, and which configurations never start.
/// </summary>
[TestFixture]
public class McpOidcCallerTests
{
    private static readonly McpCallerSubjectHasher Hasher = new(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    private static readonly Dictionary<string, string?> Settings = new()
    {
        ["Beacon:PublicBaseUrl"] = "https://beacon.example.com",
        ["Beacon:Mcp:Callers:Users:Enabled"] = "true",
        ["Beacon:Mcp:Callers:Users:AllowAnyTenantUser"] = "true",
        ["Beacon:Mcp:Callers:Oidc:Authority"] = OidcTestProvider.Authority,
        ["Beacon:Mcp:Callers:Oidc:Audience"] = OidcTestProvider.Audience,
        ["Beacon:Mcp:Callers:Oidc:RequiredScopes:0"] = OidcTestProvider.Scope,
        ["Beacon:Mcp:Callers:Oidc:AllowedClientIds:0"] = OidcTestProvider.ClientId
    };

    [Test]
    public void APersonsAccessToken_IsAccepted_WithItsSubjectClientAndScopes()
    {
        var verdict = McpOidcTokenRules.Judge(Principal(), OidcTestProvider.Options());

        verdict.Refusal.Should().BeNull();
        verdict.Subject.Should().Be(OidcTestProvider.Subject);
        verdict.ClientId.Should().Be(OidcTestProvider.ClientId);
        verdict.Scopes.Should().Equal("openid", "mcp");
    }

    private static IEnumerable<TestCaseData> Refusals()
    {
        yield return Case("another issuer", McpCallerRefusalCodes.IssuerNotAllowed, Principal(issuer: "https://id.example.test/realms/MAIN"));
        yield return Case("another audience", McpCallerRefusalCodes.AudienceNotAllowed, Principal(audience: "Beacon-Mcp"));
        yield return Case("no access-token proof", McpCallerRefusalCodes.NotAccessToken, Principal(type: "JWT"));
        yield return Case("a token Beacon did not validate itself", McpCallerRefusalCodes.NotAccessToken, new ClaimsPrincipal(new ClaimsIdentity(Principal().Claims, "Bearer")));
        yield return Case("a type stated in the payload", McpCallerRefusalCodes.NotAccessToken, Principal(type: null, extra: new Claim("typ", "at+jwt")));
        yield return Case("an ID token", McpCallerRefusalCodes.NotAccessToken, Principal(extra: new Claim("nonce", "n")));
        yield return Case("two subjects", McpCallerRefusalCodes.SubjectMissing, Principal(extra: new Claim("sub", "someone-else")));
        yield return Case("a subject too long to store", McpCallerRefusalCodes.SubjectMissing, Principal(OidcTestProvider.Claims(subject: new string('s', 201))));
        yield return Case("client credentials (RFC 9068)", McpCallerRefusalCodes.SystemNotConfigured, Principal(OidcTestProvider.Claims(subject: OidcTestProvider.ClientId)));
        yield return Case("client credentials (gty)", McpCallerRefusalCodes.SystemNotConfigured, Principal(extra: new Claim("gty", "client-credentials")));
        yield return Case("no required scope", McpCallerRefusalCodes.ScopeMissing, Principal(OidcTestProvider.Claims(scope: "openid profile")));
        yield return Case("a scope that only resembles it", McpCallerRefusalCodes.ScopeMissing, Principal(OidcTestProvider.Claims(scope: "MCP mcp.read")));
        yield return Case("an unlisted client", McpCallerRefusalCodes.ClientNotAllowed, Principal(OidcTestProvider.Claims(client: "another-client")));
        yield return Case("two clients", McpCallerRefusalCodes.ClientNotAllowed, Principal(extra: new Claim("azp", "another-client")));

        static TestCaseData Case(string name, string code, ClaimsPrincipal token) => new TestCaseData(token, code).SetArgDisplayNames(name);
    }

    [TestCaseSource(nameof(Refusals))]
    public void ATokenThatIsNotAPersonsForThisServer_IsRefusedWithItsReason(ClaimsPrincipal token, string code)
    {
        var verdict = McpOidcTokenRules.Judge(token, OidcTestProvider.Options());

        verdict.Refusal.Should().Be(code);
    }

    [Test]
    public void EveryRequiredScope_IsNeeded_InScopeOrScp_AsOneOrSeveralClaims()
    {
        var options = OidcTestProvider.Options(x => x.RequiredScopes = ["mcp", "docs"]);

        McpOidcTokenRules.Judge(Principal(), options).Refusal.Should().Be(McpCallerRefusalCodes.ScopeMissing);
        McpOidcTokenRules.Judge(Principal(extra: new Claim("scp", "docs")), options).Refusal.Should().BeNull();
    }

    [Test]
    public void AProviderWithoutAtJwt_NeedsTheConfiguredAccessTokenClaim()
    {
        var token = Principal(type: "JWT");

        McpOidcTokenRules.Judge(token, OidcTestProvider.Options(x => x.AccessTokenClaim = "scope")).Refusal.Should().BeNull();
        McpOidcTokenRules.Judge(token, OidcTestProvider.Options(x => x.AccessTokenClaim = "other")).Refusal.Should().Be(McpCallerRefusalCodes.NotAccessToken);
    }

    [Test]
    public void AnyClient_IsAcceptedOnlyByTheExplicitOptIn()
    {
        var token = Principal(OidcTestProvider.Claims(client: "registered-itself"));
        var open = OidcTestProvider.Options(x =>
        {
            x.AllowedClientIds = [];
            x.AllowAnyClient = true;
        });

        McpOidcTokenRules.Judge(token, open).Refusal.Should().BeNull();
        McpOidcTokenRules.Judge(token, OidcTestProvider.Options(x => x.AllowedClientIds = [])).Refusal.Should().Be(McpCallerRefusalCodes.ClientNotAllowed);
    }

    [Test]
    public async Task ACaller_GetsConfiguredProjectsOnly_AndTheRolesOfTheConfiguredClaim()
    {
        var options = Callers(x =>
        {
            x.ProjectIds = [3];
            x.GroupProjects = new() { ["analysts"] = [5], ["finance"] = [7] };
        });
        options.Oidc!.RolesClaim = "app_roles";

        var caller = await Mapper(options).MapAsync(
            Principal(extra: [new Claim("app_roles", "analysts"), new Claim("roles", "finance"), new Claim("groups", "finance"), new Claim("allowed_projects", "[99]")]),
            CancellationToken.None);

        caller!.Kind.Should().Be(McpCallerKind.User);
        caller.AllowedProjectIds.Should().Equal([3, 5], "only the configured claim is read");
        caller.SubjectHash.Should().Be(Hasher.Hash(OidcTestProvider.Authority, OidcTestProvider.Subject));
    }

    [Test]
    public async Task WithoutRoleAndGroupClaims_NoneIsRead()
    {
        var options = Callers(x =>
        {
            x.AllowAnyTenantUser = false;
            x.RequiredRoles = ["analysts"];
        });

        var caller = await Mapper(options).MapAsync(Principal(extra: new Claim("roles", "analysts")), CancellationToken.None);

        caller.Should().BeNull();
    }

    [Test]
    public async Task AProvisionedCaller_IsTheUserSingleSignOnKnows_AndAnUnverifiedEmailIsLeftOut()
    {
        var users = Users();
        var mapper = Mapper(Callers(x => x.AutoProvision = true), users.Object);

        var caller = await mapper.MapAsync(
            Principal(extra: [new Claim("email", "ana@example.test"), new Claim("preferred_username", "ana"), new Claim("name", "Ana")]),
            CancellationToken.None);

        caller!.BeaconUserId.Should().Be(17);
        users.Verify(x => x.GetOrCreateExternalUserAsync(
            OidcTestProvider.Subject, OidcTestProvider.Authority, "ana", null, "Ana", It.IsAny<string?>(), It.IsAny<CancellationToken>()));
    }

    [Test]
    public async Task AStoredUserWhoseSubjectDiffersInCase_IsAnotherPerson()
    {
        var mapper = Mapper(Callers(x => x.AutoProvision = true), Users(storedSubject: OidcTestProvider.Subject.ToUpperInvariant()).Object);

        var caller = await mapper.MapAsync(Principal(), CancellationToken.None);

        caller.Should().BeNull();
    }

    [Test]
    public async Task OnTheMcpRoute_ATokenBecomesAScopedCaller_CappedToTheConfiguredAudience()
    {
        using var oidc = new OidcTestProvider();
        var options = Callers(x =>
        {
            x.ProjectIds = [3];
            x.MaxDocumentAudience = DocumentAudience.Public;
        });

        var (_, user) = await RunAsync(oidc, "/beacon/mcp", oidc.Token(OidcTestProvider.Claims().Append(new Claim("max_document_audience", "Project"))), options);

        user!.FindAll("allowed_projects").Select(x => x.Value).Should().Equal("[3]");
        user.FindAll("caller_kind").Select(x => x.Value).Should().Equal("User");
        user.FindAll("max_document_audience").Select(x => x.Value).Should().Equal("Public");
    }

    [Test]
    public async Task ATokenIssuedBeforeASignOutEverywhere_IsRefused_ANewerOneIsNot()
    {
        using var oidc = new OidcTestProvider();
        var users = Users(signedOut: DateTime.UtcNow.AddMinutes(-5));
        var options = Callers(x => x.AutoProvision = true);

        var (before, _) = await RunAsync(oidc, "/beacon/mcp", oidc.Token(issuedAt: DateTime.UtcNow.AddMinutes(-6)), options, users.Object);
        var (after, user) = await RunAsync(oidc, "/beacon/mcp", oidc.Token(issuedAt: DateTime.UtcNow.AddMinutes(-4)), options, users.Object);

        before.User.FindAll("allowed_projects").Should().BeEmpty();
        before.User.FindAll("caller_kind").Should().BeEmpty();
        after.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        user!.FindAll("caller_kind").Should().ContainSingle();
    }

    [Test]
    public async Task OnTheRestApi_TheSameTokenOpensNoSession()
    {
        using var oidc = new OidcTestProvider();
        var users = Users();

        var (context, _) = await RunAsync(oidc, "/beacon/api/projects", oidc.Token(), Callers(), users.Object);

        context.User.Identity?.IsAuthenticated.Should().NotBe(true);
        users.Invocations.Should().BeEmpty("the token is refused before anyone is looked up");
    }

    [Test]
    public void TheRegistration_ValidatesWithTheProvider_AndSendsClientsThere()
    {
        var configuration = Configuration();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBeaconMcpOidcCallers(configuration);
        using var provider = services.BuildServiceProvider();

        var jwt = provider.GetRequiredService<JwtAuthenticationOptions>();
        jwt.EnableBearerAuthentication.Should().BeTrue();
        jwt.RestrictToMcp.Should().BeTrue();
        jwt.Validation.Authority.Should().Be(OidcTestProvider.Authority);
        jwt.Validation.EffectiveIssuers().Should().Equal(OidcTestProvider.Authority);
        jwt.Validation.EffectiveAudiences().Should().Equal(OidcTestProvider.Audience);
        jwt.Validation.SigningKey.Should().BeNullOrEmpty();

        var resource = provider.GetRequiredService<IOptions<McpProtectedResourceOptions>>().Value;
        resource.AuthorizationServers.Should().Equal(OidcTestProvider.Authority);
        resource.ScopesSupported.Should().Equal("mcp", "offline_access");
        Validate(configuration, jwt).Should().BeEmpty();
    }

    [Test]
    public void WithoutTheSection_OrWithUserCallersOff_NothingIsRegistered()
    {
        var services = new ServiceCollection();

        services.AddBeaconMcpOidcCallers(Configuration(("Beacon:Mcp:Callers:Users:Enabled", "false")));
        services.AddBeaconMcpOidcCallers(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Beacon:Mcp:Callers:Users:Enabled"] = "true" })
            .Build());

        services.Should().BeEmpty();
    }

    [Test]
    public void ASecondBearerSetUp_IsRefused()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new JwtAuthenticationOptions());

        services.Invoking(x => x.AddBeaconMcpOidcCallers(Configuration()))
            .Should().Throw<InvalidOperationException>().WithMessage("*already set up*");
    }

    [TestCase("Oidc:Authority", "http://id.example.test", "Authority must be")]
    [TestCase("Oidc:Authority", "http://localhost:8080", "Authority must be")]
    [TestCase("Oidc:Authority", "https://id.example.test/?tenant=1", "Authority must be")]
    [TestCase("Oidc:Authority", "https://user@id.example.test", "Authority must be")]
    [TestCase("Oidc:Authority", "https://login.microsoftonline.com/common/v2.0", "Microsoft Entra ID")]
    [TestCase("Oidc:JwksEndpoint", "http://id.example.test/jwks", "JwksEndpoint must be")]
    [TestCase("Oidc:Audience", "", "Audience is required")]
    [TestCase("Oidc:RequiredScopes:0", "mcp docs", "RequiredScopes must list")]
    [TestCase("Oidc:AllowedClientIds:0", " ", "AllowedClientIds has an empty entry")]
    [TestCase("Oidc:AllowAnyClient", "true", "choose one")]
    [TestCase("Oidc:AccessTokenClaim", "nonce", "AccessTokenClaim names a claim an ID token can carry")]
    [TestCase("Oidc:SubjectClaim", "email", "SubjectClaim must name a stable id")]
    [TestCase("Oidc:SubjectClaim", "preferred_username", "SubjectClaim must name a stable id")]
    [TestCase("Oidc:GroupsClaim", "scope", "GroupsClaim must name")]
    [TestCase("AllowedTenants:0", "11111111-1111-1111-1111-111111111111", "cannot be combined with AllowedTenants or Systems")]
    [TestCase("Users:RequiredRoles:0", "analysts", "needs Beacon:Mcp:Callers:Oidc:RolesClaim")]
    [TestCase("Users:GroupProjects:analysts:0", "3", "neither")]
    public void AConfigurationThatWouldAcceptTooMuchOrNothing_FailsStartup_NamingTheSetting(string key, string value, string expected)
    {
        var failures = Validate(Configuration(($"Beacon:Mcp:Callers:{key}", value)), MatchingJwt());

        failures.Should().Contain(x => x.Contains(expected));
        if (value.StartsWith("http", StringComparison.Ordinal))
        {
            failures.Should().NotContain(x => x.Contains(value), "a message names the setting, never its value");
        }
    }

    [Test]
    public void NoClients_NoPublicAddress_OrAnotherValidation_FailsStartup()
    {
        var other = MatchingJwt();
        other.Validation.ValidAudiences = [OidcTestProvider.Audience, "another-api"];

        Validate(Configuration(("Beacon:Mcp:Callers:Oidc:AllowedClientIds:0", null)), MatchingJwt())
            .Should().Contain(x => x.Contains("AllowedClientIds"));
        Validate(Configuration(("Beacon:PublicBaseUrl", null)), MatchingJwt())
            .Should().ContainSingle().Which.Should().Contain("Beacon:PublicBaseUrl");
        Validate(Configuration(("Beacon:PublicBaseUrl", "http://beacon.example.com")), MatchingJwt())
            .Should().ContainSingle().Which.Should().Contain("Beacon:PublicBaseUrl");
        Validate(Configuration(), other)
            .Should().ContainSingle().Which.Should().Contain("does not match the bearer JWT validation");
    }

    private static List<string> Validate(IConfiguration configuration, JwtAuthenticationOptions jwt)
    {
        var options = configuration.GetSection(McpCallerOptions.SectionName).Get<McpCallerOptions>()!;
        var result = new McpCallerOptionsValidator(jwt, configuration: configuration).Validate(null, options);

        return result.Failures?.ToList() ?? [];
    }

    private static JwtAuthenticationOptions MatchingJwt()
    {
        var jwt = new JwtAuthenticationOptions();
        OidcTestProvider.Options().ApplyTo(jwt);

        return jwt;
    }

    private static IConfiguration Configuration(params (string Key, string? Value)[] changes)
    {
        var settings = new Dictionary<string, string?>(Settings);
        foreach (var (key, value) in changes)
        {
            if (value == null)
            {
                settings.Remove(key);
                continue;
            }

            settings[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    private static McpCallerOptions Callers(Action<McpUserCallerOptions>? configure = null)
    {
        var users = new McpUserCallerOptions { Enabled = true, AllowAnyTenantUser = true, AutoProvision = false, Scope = McpCallerScope.Execute };
        configure?.Invoke(users);

        return new McpCallerOptions { Users = users, Oidc = OidcTestProvider.Options() };
    }

    private static ConfiguredMcpCallerMapper Mapper(McpCallerOptions options, IUserManagementService? users = null)
    {
        return new ConfiguredMcpCallerMapper(
            Options.Create(options),
            new MemoryCache(new MemoryCacheOptions()),
            Hasher,
            NullLogger<ConfiguredMcpCallerMapper>.Instance,
            users,
            MatchingJwt());
    }

    private static Mock<IUserManagementService> Users(string storedSubject = OidcTestProvider.Subject, DateTime? signedOut = null)
    {
        var users = new Mock<IUserManagementService>();
        users
            .Setup(x => x.GetOrCreateExternalUserAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BeaconUserData { Id = 17, ExternalId = storedSubject, UserName = "ana", IsEnabled = true, TokensValidAfter = signedOut });

        return users;
    }

    private static ClaimsPrincipal Principal(
        IEnumerable<Claim>? claims = null,
        string issuer = OidcTestProvider.Authority,
        string audience = OidcTestProvider.Audience,
        string? type = "at+jwt",
        params Claim[] extra)
    {
        var all = (claims ?? OidcTestProvider.Claims())
            .Append(new Claim("iss", issuer))
            .Append(new Claim("aud", audience))
            .Concat(extra);

        return new ClaimsPrincipal(new ValidatedTokenIdentity(all, type));
    }

    // User: what the next middleware saw; null when the request was answered before it.
    private static async Task<(HttpContext Context, ClaimsPrincipal? User)> RunAsync(
        OidcTestProvider oidc,
        string path,
        string token,
        McpCallerOptions options,
        IUserManagementService? users = null)
    {
        var jwt = MatchingJwt();
        var provider = new JwtExternalApiAuthenticationProvider(
            new HttpClient(oidc, disposeHandler: false),
            jwt,
            NullLogger<JwtExternalApiAuthenticationProvider>.Instance,
            new JwksSigningKeyCache(TimeProvider.System));
        ClaimsPrincipal? seen = null;
        var middleware = new JwtBearerAuthMiddleware(
            x =>
            {
                seen = x.User;
                return Task.CompletedTask;
            },
            jwt,
            NullLogger<JwtBearerAuthMiddleware>.Instance);
        var services = new ServiceCollection();
        if (users != null)
        {
            services.AddSingleton(users);
        }

        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        context.Request.Path = path;
        context.Request.Headers.Authorization = $"Bearer {token}";

        await middleware.InvokeAsync(context, provider, Mapper(options, users));

        return (context, seen);
    }
}
