using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using Beacon.Api.Authentication;
using Beacon.Core.HostData;
using Beacon.Core.Mcp;
using Beacon.Core.PostgreSql;
using Beacon.Gateway;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;
using Npgsql;
using NUnit.Framework;

namespace Beacon.Tests.Unit.Gateway;

/// <summary>
/// The MCP gateway applies <c>Beacon:RequestLimits</c> as a full host does: the body limits on <c>/beacon/mcp</c> and
/// <c>/beacon/api</c> (a host route keeps the server's own), and the API timeout, from which a route marked long-running is
/// still exempt in the gateway's middleware order.
/// </summary>
[TestFixture]
public class McpGatewayRequestLimitsTests
{
    // Kestrel's default MaxRequestBodySize. TestServer carries no body size feature, so the host's first step installs one.
    private const long ServerLimit = 30_000_000;

    private static readonly string EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    [TestCase("/beacon/mcp", 1024L)]
    [TestCase("/beacon/api/projects", 2048L)]
    [TestCase("/api/orders", ServerLimit)]
    public async Task TheGateway_LimitsTheBody_OnBeaconsRoutesOnly(string path, long expected)
    {
        var seen = new ConcurrentDictionary<string, long?>();
        await using var app = await StartAsync(seen);

        await app.GetTestClient().PostAsync(path, new StringContent("{}"));

        seen.Should().ContainKey(path);
        seen[path].Should().Be(expected);
    }

    [Test]
    public async Task TheApiTimeout_AppliesInTheGateway_ButNotToARouteMarkedLongRunning()
    {
        await using var app = await StartAsync(new ConcurrentDictionary<string, long?>());
        var client = app.GetTestClient();

        var unmarked = await client.GetAsync("/beacon/api/test/slow");
        var marked = await client.GetAsync("/beacon/api/test/long");

        unmarked.StatusCode.Should().Be(HttpStatusCode.GatewayTimeout);
        marked.StatusCode.Should().Be(HttpStatusCode.OK, "a long-running route owns its own timeout");
    }

    private static async Task<WebApplication> StartAsync(ConcurrentDictionary<string, long?> seen)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Beacon:EncryptionKey"] = EncryptionKey,
            ["Beacon:PublicBaseUrl"] = "https://inventhor.example.com",
            ["Beacon:RequestLimits:McpMaxBodyBytes"] = "1024",
            ["Beacon:RequestLimits:ApiMaxBodyBytes"] = "2048",
            ["Beacon:RequestLimits:ApiTimeoutSeconds"] = "1",
            ["AzureAd:TenantId"] = "11111111-2222-3333-4444-555555555555",
            ["AzureAd:ClientId"] = "66666666-7777-8888-9999-000000000000"
        });
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization();
        builder.Services.AddBeaconMcpGateway(builder.Configuration, x =>
        {
            x.ProjectName = "inventhor";
            x.Database(y => y.UsePostgreSql(NpgsqlDataSource.Create("Host=localhost;Database=unused")));
            x.Entra(builder.Configuration.GetSection("AzureAd"));
            x.Users<NoPeople>();
        });
        var hostProject = new Mock<IBeaconHostProjectGate>();
        hostProject.Setup(x => x.GetProjectIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(7);
        builder.Services.Replace(ServiceDescriptor.Singleton(hostProject.Object));

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Features.Set<IHttpMaxRequestBodySizeFeature>(new BodySizeFeature { MaxRequestBodySize = ServerLimit });
            await next(context);
        });
        app.UseBeaconMcpGateway();
        app.Use(async (context, next) =>
        {
            // The limit the request carries past the gateway's part of the pipeline: what the server enforces on reading.
            seen[context.Request.Path.Value!] = context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize;
            await next(context);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPost("/api/orders", () => Results.NoContent());
        app.MapPost("/beacon/api/projects", () => Results.NoContent());
        app.MapGet("/beacon/api/test/slow", async (HttpContext context) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), context.RequestAborted);

            return Results.Ok();
        });
        app.MapGet("/beacon/api/test/long", async (HttpContext context) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1500), context.RequestAborted);

                return Results.Ok();
            })
            .WithBeaconLongRunning();
        app.MapBeaconMcpGateway();
        await app.StartAsync();

        return app;
    }

    private sealed class NoPeople : IMcpHostUserResolver
    {
        public Task<McpHostUser?> FindAsync(McpTokenIdentity token, CancellationToken cancellationToken) => Task.FromResult<McpHostUser?>(null);
    }

    private sealed class BodySizeFeature : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;

        public long? MaxRequestBodySize { get; set; }
    }
}
