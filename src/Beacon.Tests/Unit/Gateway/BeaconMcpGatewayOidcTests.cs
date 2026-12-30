using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NUnit.Framework;
using Beacon.Core.Authentication;
using Beacon.Core.Authentication.Providers;
using Beacon.Core.Configuration;
using Beacon.Core.Mcp;
using Beacon.Core.PostgreSql;
using Beacon.Gateway;
using Beacon.Testing;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.Gateway;

/// <summary>
/// The gateway with <c>Oidc(...)</c> in place of <c>Entra(...)</c>, over HTTP: the provider's tokens are validated with the
/// keys its discovery document names, its people are the host's users, and MCP clients are sent to it to sign in.
/// </summary>
[TestFixture]
public class BeaconMcpGatewayOidcTests
{
    private static readonly string EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    [Test]
    public async Task AKnownPersonsToken_InitializesASession_AndEveryOtherTokenIsRefused()
    {
        using var oidc = new OidcTestProvider();
        await using var app = await StartAsync(x => x.Services.Replace(ServiceDescriptor.Transient(y => new JwtExternalApiAuthenticationProvider(
            new HttpClient(oidc, disposeHandler: false),
            y.GetRequiredService<JwtAuthenticationOptions>(),
            y.GetRequiredService<ILogger<JwtExternalApiAuthenticationProvider>>(),
            new JwksSigningKeyCache(TimeProvider.System)))));

        (await InitializeAsync(app, oidc.Token())).Should().Be(HttpStatusCode.OK);
        (await InitializeAsync(app, oidc.Token(issuer: "https://id.example.test/realms/other"))).Should().Be(HttpStatusCode.Unauthorized);
        (await InitializeAsync(app, oidc.Token(audience: "another-api"))).Should().Be(HttpStatusCode.Unauthorized);
        (await InitializeAsync(app, oidc.Token(expires: DateTime.UtcNow.AddHours(-1)))).Should().Be(HttpStatusCode.Unauthorized);
        (await InitializeAsync(app, oidc.SymmetricToken())).Should().Be(HttpStatusCode.Unauthorized);
        (await InitializeAsync(app, oidc.UnsignedToken())).Should().Be(HttpStatusCode.Unauthorized);
        (await InitializeAsync(app, oidc.Token(OidcTestProvider.Claims(scope: "openid")))).Should().Be(HttpStatusCode.Forbidden);
        (await InitializeAsync(app, oidc.Token(OidcTestProvider.Claims(client: "another-client")))).Should().Be(HttpStatusCode.Forbidden);
        (await InitializeAsync(app, oidc.Token(OidcTestProvider.Claims(subject: "a-stranger")))).Should().Be(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task TheDiscoveryDocument_NamesTheAuthorityAndThePublicAddress_WhateverTheHostHeaderSays()
    {
        await using var app = await StartAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, "/.well-known/oauth-protected-resource");
        request.Headers.Host = "attacker.example";

        var response = await app.GetTestClient().SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        var document = JsonNode.Parse(body)!;

        document["resource"]!.GetValue<string>().Should().Be("https://orders.example.com/beacon/mcp");
        document["authorization_servers"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal(OidcTestProvider.Authority);
        document["scopes_supported"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal("mcp", "offline_access");
        body.Should().NotContain("attacker.example");
    }

    [Test]
    public async Task ATestHost_ConnectsARealMcpClient_WithTokensShapedLikeTheProviders()
    {
        var tokens = McpTestTokens.ForOidc(OidcTestProvider.Authority, OidcTestProvider.Audience);
        await using var app = await StartAsync(x => x.Services.TrustMcpTestTokens(tokens));

        await using var client = await McpTestClient.ConnectAsync(
            app.GetTestClient(),
            tokens.For(OidcTestProvider.Subject, scope: OidcTestProvider.Scope, clientId: OidcTestProvider.ClientId));

        client.Should().NotBeNull();
    }

    [Test]
    public void TheComposition_ChecksTheProvidersTokensOnMcpOnly()
    {
        using var provider = Services(x => x.Oidc(Configure)).BuildServiceProvider();

        var jwt = provider.GetRequiredService<JwtAuthenticationOptions>();
        jwt.Validation.Authority.Should().Be(OidcTestProvider.Authority);
        jwt.Validation.JwksEndpoint.Should().BeNull();
        jwt.RestrictToMcp.Should().BeTrue();
        provider.GetRequiredService<IOptions<HostUserMcpCallerOptions>>().Value.Oidc!.AllowedClientIds.Should().Equal(OidcTestProvider.ClientId);
    }

    [Test]
    public void AProviderSetUpUnsafely_OrNextToEntra_IsRefusedAtStartup()
    {
        Refusal(x => x.Oidc(y => y.Authority = "http://id.example.test"))
            .Should().Contain("Oidc:Authority").And.Contain("Oidc:Audience").And.Contain("Oidc:RequiredScopes").And.Contain("Oidc:AllowedClientIds");
        Refusal(x => x.Oidc(y =>
        {
            Configure(y);
            y.RolesClaim = "roles";
        })).Should().Contain("no effect in a gateway");
        Refusal(x =>
        {
            x.Oidc(Configure);
            x.Entra(new ConfigurationBuilder().Build().GetSection("AzureAd"));
        }).Should().Contain("both set");
        Refusal(x => x.Oidc(Configure), publicBaseUrl: null).Should().Contain("Beacon:PublicBaseUrl");

        static string Refusal(Action<BeaconMcpGatewayOptions> identity, string? publicBaseUrl = "https://orders.example.com")
        {
            var act = () => Services(identity, publicBaseUrl);

            return act.Should().Throw<InvalidOperationException>().Which.Message;
        }
    }

    private static void Configure(McpOidcOptions options)
    {
        options.Authority = OidcTestProvider.Authority;
        options.Audience = OidcTestProvider.Audience;
        options.RequiredScopes = [OidcTestProvider.Scope];
        options.AllowedClientIds = [OidcTestProvider.ClientId];
    }

    private static ServiceCollection Services(Action<BeaconMcpGatewayOptions> identity, string? publicBaseUrl = "https://orders.example.com")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(Settings(publicBaseUrl)).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddBeaconMcpGateway(configuration, x => Compose(x, identity));

        return services;
    }

    private static Dictionary<string, string?> Settings(string? publicBaseUrl) => new()
    {
        ["Beacon:EncryptionKey"] = EncryptionKey,
        ["Beacon:PublicBaseUrl"] = publicBaseUrl
    };

    private static void Compose(BeaconMcpGatewayOptions options, Action<BeaconMcpGatewayOptions> identity)
    {
        options.ProjectName = "orders";
        options.Database(db => db.UsePostgreSql(NpgsqlDataSource.Create("Host=localhost;Database=unused")));
        options.Users<McpTestUsers>();
        identity(options);
    }

    private static async Task<WebApplication> StartAsync(Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(Settings("https://orders.example.com"));
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddBeaconMcpGateway(builder.Configuration, x => Compose(x, y => y.Oidc(Configure)));
        builder.Services.UseMcpTestUsers(new McpTestUsers().Add(OidcTestProvider.Subject, "42", "Ada Lovelace", new Claim("app_user_id", "42")));
        builder.Services.UseMcpTestHostProject(7);
        configure?.Invoke(builder);

        var app = builder.Build();
        app.UseBeaconMcpGateway();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapBeaconMcpGateway();
        await app.StartAsync();

        return app;
    }

    private static async Task<HttpStatusCode> InitializeAsync(WebApplication app, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/beacon/mcp")
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await app.GetTestClient().SendAsync(request);

        return response.StatusCode;
    }
}
