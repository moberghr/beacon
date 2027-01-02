using System.Net;
using System.Security.Claims;
using System.Text;
using Beacon.Api.Endpoints;
using Beacon.Core.Authorization;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Mcp;
using Beacon.Core.SecurityAudit;
using Beacon.MCP;
using Beacon.MCP.Services;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostEndpoints;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// §1.7 — under the standard mapping (<c>MapBeaconMcp()</c>) the route's policy refuses a caller before the MCP layer runs.
/// That 403 leaves one <c>auth.mcp_request_refused</c> event, tool calls included, bounded by the same limiter as the
/// refusals inside the MCP layer, and is answered as before.
/// </summary>
[TestFixture]
public class McpRouteRefusalAuditTests
{
    private const string CallerText = "ada@example.com select 1 from loans";

    [Test]
    public async Task ARefusedToolCall_Is403_AndLeavesOneEvent_HoweverOftenItRepeats()
    {
        var audit = new RecordingSecurityAudit();
        await using var host = await StartAsync(audit, Caller(McpCallerScope.Read));

        for (var i = 0; i < 5; i++)
        {
            (await PostAsync(host, "tools/call")).Should().Be(HttpStatusCode.Forbidden);
        }

        var auditEvent = audit.Single("reporting", "ada@example.com", "Ada Lovelace", "api_thing_by_id");
        auditEvent.Action.Should().Be(SecurityAuditActions.McpRequestRefused);
        auditEvent.Outcome.Should().Be(SecurityAuditOutcomes.Refused);
        auditEvent.DetailsJson.Should().Be("{\"reason\":\"no_execute_scope\",\"method\":\"tools_call\"}");
        host.AuditLogs.Should().BeEmpty("the call never reached the MCP layer");
    }

    [TestCase("initialize", "initialize")]
    [TestCase("ping", "ping")]
    [TestCase("tools/list", "tools_list")]
    [TestCase("server/discover", "server_discover")]
    [TestCase("notifications/initialized", "other")]
    [TestCase(CallerText, "other")]
    public async Task TheMethod_ReachesTheTrailOnlyAsAFixedCode(string method, string code)
    {
        var audit = new RecordingSecurityAudit();
        await using var host = await StartAsync(audit, Caller(McpCallerScope.Read));

        (await PostAsync(host, method)).Should().Be(HttpStatusCode.Forbidden);

        audit.Single("ada@example.com", "loans").DetailsJson.Should().Be($"{{\"reason\":\"no_execute_scope\",\"method\":\"{code}\"}}");
    }

    [Test]
    public async Task ARequestThatNamesNoMethod_IsRecordedAsOther_Once()
    {
        var audit = new RecordingSecurityAudit();
        await using var host = await StartAsync(audit, Caller(McpCallerScope.Read));
        var client = host.App.GetTestClient();

        foreach (var body in new[] { "", "not json", "[]", "{\"method\":5}", "{\"method\":\"\\ud800\"}", "{\"padding\":\"" + new string('x', 20_000) + "\",\"method\":\"tools/list\"}" })
        {
            (await SendAsync(host, body)).Should().Be(HttpStatusCode.Forbidden);
        }

        (await client.GetAsync(McpDiscoveryPaths.McpPath)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.DeleteAsync(McpDiscoveryPaths.McpPath)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        audit.Single().DetailsJson.Should().Be("{\"reason\":\"no_execute_scope\",\"method\":\"other\"}");
    }

    [Test]
    public async Task ABrowserSession_IsRecordedWithItsOwnReason()
    {
        var audit = new RecordingSecurityAudit();
        var session = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "9")], "Cookies"));
        await using var host = await StartAsync(audit, session);

        (await PostAsync(host, "tools/list")).Should().Be(HttpStatusCode.Forbidden);

        audit.Single().DetailsJson.Should().Be("{\"reason\":\"browser_session\",\"method\":\"tools_list\"}");
    }

    [Test]
    public async Task ACallerThatIsNotSignedIn_IsChallenged_AndLeavesNoEvent()
    {
        var audit = new RecordingSecurityAudit();
        await using var host = await StartAsync(audit, null);

        (await PostAsync(host, "initialize")).Should().Be(HttpStatusCode.Unauthorized);

        audit.Events.Should().BeEmpty("a 401 asks for a credential: the first step of every client that signs in");
    }

    [Test]
    public async Task AnAdmittedCaller_LeavesNoEvent()
    {
        var audit = new RecordingSecurityAudit();
        await using var host = await StartAsync(audit, Caller(McpCallerScope.Execute));

        (await PostAsync(host, "initialize")).Should().Be(HttpStatusCode.OK);

        audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task ARefusalByAPolicyTheHostAdded_LeavesNoEvent()
    {
        // None of Beacon's reasons would be true of it.
        var audit = new RecordingSecurityAudit();
        await using var host = await StartAsync(
            audit,
            Caller(McpCallerScope.Execute),
            mapMcp: x => x.MapBeaconMcp().RequireAuthorization(y => y.RequireClaim("of_the_host")));

        (await PostAsync(host, "initialize")).Should().Be(HttpStatusCode.Forbidden);

        audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task ACallerServedDocumentsOnly_LeavesOneEvent_OfTheRefusalThatDecided()
    {
        var narrow = Enum.GetValues<DocumentAudience>().First(x => DocumentAudienceScope.Of(x).DocumentsOnly);
        var withoutScope = new RecordingSecurityAudit();
        await using (var host = await StartAsync(withoutScope, Caller(McpCallerScope.Read, narrow)))
        {
            (await PostAsync(host, "resources/list")).Should().Be(HttpStatusCode.Forbidden);
        }

        withoutScope.Single().Action.Should().Be(SecurityAuditActions.McpRequestRefused);

        // With the scope the route admits it, and the MCP layer refuses it for the audience.
        var withScope = new RecordingSecurityAudit();
        await using (var host = await StartAsync(withScope, Caller(McpCallerScope.Execute, narrow), x => x.AddScoped<DocumentAudienceRefusals>()))
        {
            await using var client = await ConnectAsync(host);
            var list = async () => await client.SendRequestAsync(new JsonRpcRequest { Method = "resources/list" });
            (await list.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("imported documents only");
        }

        withScope.Single().Action.Should().Be(SecurityAuditActions.DocumentAudienceRefused);
    }

    [Test]
    public async Task ARecorderThatFails_DoesNotChangeTheRefusal()
    {
        var recorder = new Mock<ISecurityAuditRecorder>();
        recorder
            .Setup(x => x.RecordAsync(It.IsAny<SecurityAuditEntry>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no trail"));
        await using var host = await StartAsync(new RecordingSecurityAudit(), Caller(McpCallerScope.Read), x => x.AddSingleton(recorder.Object));

        (await PostAsync(host, "tools/call")).Should().Be(HttpStatusCode.Forbidden);

        recorder.Verify(x => x.RecordAsync(It.IsAny<SecurityAuditEntry>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task TheDecision_IsTheInnerEvaluators_AndTheBodyIsHandedOnFromItsStart()
    {
        var audit = new RecordingSecurityAudit();
        var context = Request(audit, new MemoryStream(Encoding.UTF8.GetBytes(Body("tools/call"))));
        var refused = PolicyAuthorizationResult.Forbid();

        var result = await EvaluateAsync(context, refused);

        result.Should().BeSameAs(refused);
        audit.Single().DetailsJson.Should().Contain("tools_call");
        using var reader = new StreamReader(context.Request.Body);
        (await reader.ReadToEndAsync()).Should().Be(Body("tools/call"));
    }

    [Test]
    public async Task ABodyThatNeverArrives_DelaysTheRefusalOnlyBriefly_AndIsRecordedAsOther()
    {
        var audit = new RecordingSecurityAudit();

        var result = await EvaluateAsync(Request(audit, new SilentStream()), PolicyAuthorizationResult.Forbid())
            .WaitAsync(McpRouteRefusalPolicyEvaluator.BodyTimeout + TimeSpan.FromSeconds(20));

        result.Forbidden.Should().BeTrue();
        audit.Single().DetailsJson.Should().Contain("\"method\":\"other\"");
    }

    [Test]
    public async Task AnotherRoute_IsNotRecorded()
    {
        var audit = new RecordingSecurityAudit();
        var context = Request(audit, new MemoryStream(Encoding.UTF8.GetBytes(Body("tools/call"))));
        context.Request.Path = "/beacon/mcp-playground";

        await EvaluateAsync(context, PolicyAuthorizationResult.Forbid());

        audit.Events.Should().BeEmpty();
    }

    [Test]
    public void AddBeaconMcp_KeepsTheHostsOwnPolicyEvaluator_AsTheOneThatDecides()
    {
        var hosts = Mock.Of<IPolicyEvaluator>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(hosts);
        Beacon.MCP.ServiceConfiguration.AddBeaconMcp(services);
        using var provider = services.BuildServiceProvider();

        var evaluator = provider.GetRequiredService<IPolicyEvaluator>();
        evaluator.Should().BeOfType<McpRouteRefusalPolicyEvaluator>();
        evaluator.AuthenticateAsync(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(), new DefaultHttpContext());

        Mock.Get(hosts).Verify(x => x.AuthenticateAsync(It.IsAny<AuthorizationPolicy>(), It.IsAny<HttpContext>()), Times.Once);
    }

    private static ClaimsPrincipal Caller(McpCallerScope scope, DocumentAudience audience = DocumentAudience.Project)
    {
        return HostEndpointTestHost.McpPrincipal(
            new McpCaller(McpCallerKind.System, "reporting", HostEndpointTestHost.CallerHash, null, [HostEndpointTestHost.ProjectId], scope, [])
            {
                MaxDocumentAudience = audience
            });
    }

    // AddBeaconMcp and MapBeaconMcp as a host wires them, with a result handler of the host's own registered last.
    private static Task<HostEndpointTestHost> StartAsync(
        RecordingSecurityAudit audit,
        ClaimsPrincipal? user,
        Action<IServiceCollection>? services = null,
        Action<WebApplication>? mapMcp = null)
    {
        return HostEndpointTestHost.StartAsync(
            withMcpServer: true,
            services: x =>
            {
                x.AddBeaconApiAuthorization();
                x.AddScoped(y => audit.For(y.GetRequiredService<IBeaconActorAccessor>()));
                x.AddSingleton<IAuthorizationMiddlewareResultHandler, StatusCodeResultHandler>();
                services?.Invoke(x);
            },
            beforeMcp: x => x.Use(async (context, next) =>
            {
                if (user != null)
                {
                    context.User = user;
                }

                await next(context);
            }),
            mapMcp: mapMcp ?? (x => x.MapBeaconMcp()));
    }

    private static string Body(string method)
    {
        return $$"""{"jsonrpc":"2.0","id":1,"params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"},"name":"api_thing_by_id"},"method":"{{method}}"}""";
    }

    private static Task<HttpStatusCode> PostAsync(HostEndpointTestHost host, string method)
    {
        return SendAsync(host, Body(method));
    }

    private static async Task<HttpStatusCode> SendAsync(HostEndpointTestHost host, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, McpDiscoveryPaths.McpPath)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = await host.App.GetTestClient().SendAsync(request);

        return response.StatusCode;
    }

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

        return await McpClient.CreateAsync(transport);
    }

    private static DefaultHttpContext Request(RecordingSecurityAudit audit, Stream body)
    {
        var context = new DefaultHttpContext
        {
            User = Caller(McpCallerScope.Read),
            RequestServices = new ServiceCollection()
                .AddLogging()
                .AddSingleton<ISecurityAuditRecorder>(audit)
                .AddSingleton<McpScopeRefusalAuditLimiter>()
                .BuildServiceProvider()
        };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = McpDiscoveryPaths.McpPath;
        context.Request.Body = body;
        context.SetEndpoint(new Endpoint(null, EndpointMetadataCollection.Empty, "mcp"));

        return context;
    }

    private static Task<PolicyAuthorizationResult> EvaluateAsync(HttpContext context, PolicyAuthorizationResult decision)
    {
        var inner = new Mock<IPolicyEvaluator>();
        inner
            .Setup(x => x.AuthorizeAsync(It.IsAny<AuthorizationPolicy>(), It.IsAny<AuthenticateResult>(), It.IsAny<HttpContext>(), It.IsAny<object?>()))
            .ReturnsAsync(decision);

        return new McpRouteRefusalPolicyEvaluator(inner.Object)
            .AuthorizeAsync(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(), AuthenticateResult.NoResult(), context, context);
    }

    /// <summary>A body whose bytes never come: a read ends only when it is cancelled.</summary>
    private sealed class SilentStream : MemoryStream
    {
        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            return 0;
        }
    }

    /// <summary>Writes 401/403 directly so no authentication scheme is needed for Forbid/Challenge.</summary>
    private sealed class StatusCodeResultHandler : IAuthorizationMiddlewareResultHandler
    {
        public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (authorizeResult.Succeeded)
            {
                return next(context);
            }

            context.Response.StatusCode = authorizeResult.Forbidden
                ? StatusCodes.Status403Forbidden
                : StatusCodes.Status401Unauthorized;

            return Task.CompletedTask;
        }
    }
}
