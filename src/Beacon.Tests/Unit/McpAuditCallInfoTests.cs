using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Moq;
using NUnit.Framework;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Mcp;
using Beacon.MCP.Services;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostEndpoints;

namespace Beacon.Tests.Unit;

/// <summary>
/// The call info on an MCP audit row: a system caller's configured name (never a user caller's, whatever its claims say),
/// the client's name and version when short and in a safe character set (dropped otherwise), and a host endpoint's status
/// code and response size only when the caller passes them. Over a real MCP session, the <c>clientInfo</c> the client sent at
/// <c>initialize</c> reaches the row of a later <c>tools/call</c>, also of a call the scope filter refuses.
/// </summary>
[TestFixture]
public class McpAuditCallInfoTests
{
    [Test]
    public async Task ASystemCaller_StoresItsName()
    {
        var log = await LogAsync(Caller(nameof(McpCallerKind.System), "routine-runner"));

        log.CallerKind.Should().Be("System");
        log.CallerName.Should().Be("routine-runner");
    }

    [Test]
    public async Task AUserCaller_StoresNoName_EvenWithANameClaim()
    {
        var log = await LogAsync(Caller(nameof(McpCallerKind.User), "Ana Anić"));

        log.CallerKind.Should().Be("User");
        log.CallerName.Should().BeNull("a user caller's name may be a person's; the user is on the row by id");
    }

    [Test]
    public async Task ACallerWithoutAKind_StoresNoName()
    {
        var log = await LogAsync(Caller(null, "routine-runner"));

        log.CallerName.Should().BeNull("an API key or session caller is not a configured system");
    }

    [Test]
    public async Task ASystemNameLongerThanTheColumn_IsBounded()
    {
        var log = await LogAsync(Caller(nameof(McpCallerKind.System), new string('r', 250)));

        log.CallerName.Should().Be(new string('r', 200));
    }

    [Test]
    public async Task TheClientsNameAndVersion_AreStored()
    {
        var log = await LogAsync(Caller(null, null), new McpCallClient { Name = "Claude Code (insiders) @scope/agent", Version = "0.9.0-beta.1+build.5" });

        log.ClientName.Should().Be("Claude Code (insiders) @scope/agent");
        log.ClientVersion.Should().Be("0.9.0-beta.1+build.5");
    }

    [TestCase("inject\nforged=1", "1.0.0 <b>")]
    [TestCase("<script>", "1.0 beta")]
    [TestCase("name;drop", "1.0\r\n")]
    [TestCase("", "")]
    public async Task AClientValueOutsideTheSafeCharacters_IsDropped(string name, string version)
    {
        var log = await LogAsync(Caller(null, null), new McpCallClient { Name = name, Version = version });

        log.ClientName.Should().BeNull();
        log.ClientVersion.Should().BeNull();
    }

    [Test]
    public async Task AClientValueLongerThanItsColumn_IsDropped_NeverCut()
    {
        var kept = await LogAsync(Caller(null, null), new McpCallClient { Name = new string('n', 100), Version = new string('1', 50) });
        var dropped = await LogAsync(Caller(null, null), new McpCallClient { Name = new string('n', 101), Version = new string('1', 51) });

        kept.ClientName.Should().HaveLength(100);
        kept.ClientVersion.Should().HaveLength(50);
        dropped.ClientName.Should().BeNull();
        dropped.ClientVersion.Should().BeNull();
    }

    [Test]
    public async Task NoClientInfo_LeavesTheClientColumnsNull()
    {
        var log = await LogAsync(Caller(null, null));

        log.ClientName.Should().BeNull();
        log.ClientVersion.Should().BeNull();
    }

    [Test]
    public async Task AHostEndpointsAnswer_IsStoredWhenPassed_AndNullByDefault()
    {
        var answered = await LogAsync(Caller(null, null), httpStatusCode: 404, responseBytes: 37);
        var other = await LogAsync(Caller(null, null));

        answered.HttpStatusCode.Should().Be(404);
        answered.ResponseBytes.Should().Be(37);
        other.HttpStatusCode.Should().BeNull();
        other.ResponseBytes.Should().BeNull();
    }

    [Test]
    public async Task OverAnMcpSession_AHostEndpointCall_IsAuditedWithTheClientTheCallerAndTheAnswer()
    {
        var caller = HostEndpointTestHost.SystemCaller(HostEndpointTestClaims.Permission(HostEndpointTestHost.ViewThings));
        await using var host = await StartHostAsync(caller);
        await using var client = await ConnectAsync(host);

        var result = await client.CallToolAsync("api_thing_by_id", new Dictionary<string, object?> { ["id"] = 3 });

        result.IsError.Should().NotBe(true);
        var row = host.AuditLogs.Should().ContainSingle().Subject;
        row.Should().BeEquivalentTo(
            new { Tool = "api_thing_by_id", CallerName = "routine-runner", ClientName = "Beacon Tests", ClientVersion = "1.2.3-test", HttpStatusCode = (int?)200 },
            x => x.ExcludingMissingMembers());
        row.ResponseBytes.Should().BeGreaterThan(0);
    }

    [Test]
    public async Task OverAnMcpSession_ACallTheScopeFilterRefuses_StillCarriesTheClient_AndNoAnswer()
    {
        var caller = new McpCaller(
            McpCallerKind.System,
            "reporting",
            HostEndpointTestHost.CallerHash,
            null,
            [HostEndpointTestHost.ProjectId],
            McpCallerScope.Read,
            [HostEndpointTestClaims.Permission(HostEndpointTestHost.ViewThings)]);
        await using var host = await StartHostAsync(caller);
        await using var client = await ConnectAsync(host);

        var result = await client.CallToolAsync("api_thing_by_id", new Dictionary<string, object?> { ["id"] = 3 });

        result.IsError.Should().BeTrue();
        host.AuditLogs.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { CallerName = "reporting", ClientName = "Beacon Tests", ClientVersion = "1.2.3-test", HttpStatusCode = (int?)null, ResponseBytes = (int?)null },
            x => x.ExcludingMissingMembers());
    }

    // The principal Beacon's bearer authentication mints for a mapped caller on /beacon/mcp.
    private static Task<HostEndpointTestHost> StartHostAsync(McpCaller caller) =>
        HostEndpointTestHost.StartAsync(
            withMcpServer: true,
            beforeMcp: x => x.Use(async (context, next) =>
            {
                context.User = HostEndpointTestHost.McpPrincipal(caller);
                context.Items[typeof(McpCaller)] = caller;
                await next(context);
            }));

    private static async Task<McpClient> ConnectAsync(HostEndpointTestHost host)
    {
        var httpClient = host.App.GetTestClient();
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(httpClient.BaseAddress!, McpDiscoveryPaths.McpPath),
                TransportMode = HttpTransportMode.StreamableHttp
            },
            httpClient,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);

        return await McpClient.CreateAsync(
            transport,
            new McpClientOptions { ClientInfo = new Implementation { Name = "Beacon Tests", Version = "1.2.3-test" } });
    }

    private static DefaultHttpContext Caller(string? kind, string? name)
    {
        var claims = new List<Claim>();
        if (kind != null)
        {
            claims.Add(new Claim(McpCallerClaimTypes.CallerKind, kind));
            claims.Add(new Claim(McpCallerClaimTypes.CallerHash, new string('c', 64)));
        }

        if (name != null)
        {
            claims.Add(new Claim(McpCallerClaimTypes.CallerName, name));
        }

        return new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")) };
    }

    private static async Task<McpAuditLog> LogAsync(
        HttpContext httpContext, McpCallClient? client = null, int? httpStatusCode = null, int? responseBytes = null)
    {
        var logs = new List<McpAuditLog>();
        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new AuditCapturingContext(logs));

        var service = new McpAuditService(
            factory.Object,
            SettingsProviderMock.Create().Object,
            new HttpContextAccessor { HttpContext = httpContext },
            Options.Create(new McpDeploymentOptions()),
            NullLogger<McpAuditService>.Instance,
            new McpAuditOutcome(),
            Options.Create(new BeaconTelemetryOptions()),
            NullLoggerFactory.Instance,
            TestMcpAudit.ContentHasher,
            new McpStatementLog(),
            callClient: client);

        await service.LogToolCallAsync(
            userId: 1,
            tool: "api_orders",
            parameters: "{}",
            dataSourceId: null,
            projectId: 42,
            executionTimeMs: 3,
            resultRowCount: null,
            errorMessage: null,
            ct: CancellationToken.None,
            httpStatusCode: httpStatusCode,
            responseBytes: responseBytes);

        logs.Should().ContainSingle();

        return logs[0];
    }

    /// <summary>Captures the audit rows the service adds; no database (§4.7).</summary>
    private sealed class AuditCapturingContext : BeaconContext
    {
        private static readonly DbContextOptions<AuditCapturingContext> ContextOptions =
            new DbContextOptionsBuilder<AuditCapturingContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .Options;

        private readonly Mock<DbSet<McpAuditLog>> _set = new();

        public AuditCapturingContext(List<McpAuditLog> logs) : base(ContextOptions, "beacon")
        {
            _set.Setup(x => x.Add(It.IsAny<McpAuditLog>())).Callback<McpAuditLog>(logs.Add);
        }

        public override DbSet<TEntity> Set<TEntity>() where TEntity : class
        {
            if (typeof(TEntity) == typeof(McpAuditLog))
            {
                return (DbSet<TEntity>)(object)_set.Object;
            }

            return base.Set<TEntity>();
        }

        public override int SaveChanges() => 0;

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}
