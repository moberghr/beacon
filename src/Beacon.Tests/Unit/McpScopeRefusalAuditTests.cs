using System.Security.Claims;
using Beacon.Core.Authorization;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Mcp;
using Beacon.Core.SecurityAudit;
using Beacon.MCP.Services;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostEndpoints;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// §1.7 — a request other than a tool call that <see cref="McpScopeMessageFilter"/> refuses leaves one
/// <c>auth.mcp_request_refused</c> security event: the caller, the reason and the method as codes, never the caller's
/// text. Repeats are bounded by <see cref="McpScopeRefusalAuditLimiter"/>, tool calls stay in the MCP audit, and the
/// refusal itself never depends on its record.
/// </summary>
[TestFixture]
public class McpScopeRefusalAuditTests
{
    private static readonly BeaconActor KeyActor = new("ext-ada", false) { Kind = BeaconPrincipalKind.ApiKey, BeaconUserId = 7, ApiKeyId = 3, IsActiveUser = true };

    [Test]
    public async Task ASignedInCallerWithoutTheScope_LeavesOneEvent_WithTheCallerAndTheReason()
    {
        var audit = new RecordingSecurityAudit(KeyActor);
        using var services = Services(audit);

        var act = () => RefuseAsync("tools/list", ReadKey(3), services);

        (await act.Should().ThrowAsync<McpProtocolException>())
            .Which.Should().Match<McpProtocolException>(x => x.ErrorCode == McpErrorCode.InvalidRequest && x.Message == McpScopeCallToolFilter.MissingScopeMessage);
        var auditEvent = audit.Single("ext-ada", "tools/list");
        auditEvent.Should().BeEquivalentTo(
            new
            {
                Action = SecurityAuditActions.McpRequestRefused,
                Category = SecurityAuditCategories.Auth,
                Outcome = SecurityAuditOutcomes.Refused,
                ActorKind = SecurityAuditActorKinds.ApiKey,
                ActorUserId = (int?)7,
                ApiKeyId = (int?)3,
                DetailsJson = "{\"reason\":\"no_execute_scope\",\"method\":\"tools_list\"}"
            },
            x => x.ExcludingMissingMembers());
        audit.Ways.Should().Equal("recorded");
    }

    [Test]
    public async Task ABrowserSession_IsRecordedWithItsOwnReason()
    {
        var audit = new RecordingSecurityAudit(RecordingSecurityAudit.User(9, "ext-ada"));
        using var services = Services(audit);
        var session = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "ext-ada")], "Cookies"));

        await Refused(() => RefuseAsync("resources/read", session, services), McpScopeCallToolFilter.SessionMessage);

        var auditEvent = audit.Single("ext-ada");
        auditEvent.ActorKind.Should().Be(SecurityAuditActorKinds.User);
        auditEvent.ActorUserId.Should().Be(9);
        auditEvent.DetailsJson.Should().Be("{\"reason\":\"browser_session\",\"method\":\"resources_read\"}");
    }

    [Test]
    public async Task ACallerThatIsNotSignedIn_IsRecordedAsNobody_AndOnlyOncePerMethodHoweverOftenItRepeats()
    {
        // The recorder's own caller is a user here: the event must not take it for a request nobody signed.
        var audit = new RecordingSecurityAudit(RecordingSecurityAudit.User(9, "ext-ada"));
        using var services = Services(audit);

        for (var i = 0; i < 50; i++)
        {
            await Refused(() => RefuseAsync("tools/list", null, services), McpScopeCallToolFilter.UnauthenticatedMessage);
            await Refused(() => RefuseAsync("prompts/list", new ClaimsPrincipal(new ClaimsIdentity()), services), McpScopeCallToolFilter.UnauthenticatedMessage);
        }

        audit.Events.Should().HaveCount(2, "callers that are not signed in share one budget: one event per method");
        audit.Events.Should().OnlyContain(x => x.ActorKind == SecurityAuditActorKinds.Anonymous && x.ActorUserId == null && x.ApiKeyId == null && x.CallerHash == null);
        audit.Events.Select(x => x.DetailsJson).Should().Equal(
            "{\"reason\":\"not_signed_in\",\"method\":\"tools_list\"}",
            "{\"reason\":\"not_signed_in\",\"method\":\"prompts_list\"}");
    }

    [Test]
    public async Task RepeatedRefusals_OfOneCaller_AreRecordedOnce_AndAnotherCallerHasItsOwnEvent()
    {
        var audit = new RecordingSecurityAudit(KeyActor);
        using var services = Services(audit);

        foreach (var method in new[] { "tools/list", "tools/list", "made/up-1", "made/up-2", "tools/list" })
        {
            await Refused(() => RefuseAsync(method, ReadKey(3), services), McpScopeCallToolFilter.MissingScopeMessage);
        }

        audit.Events.Select(x => x.DetailsJson).Should().Equal(
            ["{\"reason\":\"no_execute_scope\",\"method\":\"tools_list\"}", "{\"reason\":\"no_execute_scope\",\"method\":\"other\"}"],
            "one caller leaves one event per reason and method code in a window, and made-up methods share one code");

        await Refused(() => RefuseAsync("tools/list", ReadKey(4), services), McpScopeCallToolFilter.MissingScopeMessage);

        audit.Events.Should().HaveCount(3);
    }

    [TestCase("tools/list", "tools_list")]
    [TestCase("resources/list", "resources_list")]
    [TestCase("resources/templates/list", "resources_templates_list")]
    [TestCase("resources/read", "resources_read")]
    [TestCase("resources/subscribe", "resources_subscribe")]
    [TestCase("resources/unsubscribe", "resources_unsubscribe")]
    [TestCase("prompts/list", "prompts_list")]
    [TestCase("prompts/get", "prompts_get")]
    [TestCase("completion/complete", "completion_complete")]
    [TestCase("logging/setLevel", "logging_set_level")]
    [TestCase("server/discover", "server_discover")]
    [TestCase("anything/else", "other")]
    [TestCase("TOOLS/LIST", "other")]
    [TestCase("ada@example.com select 1 from loans", "other")]
    [TestCase("", "other")]
    public async Task TheMethod_ReachesTheTrailOnlyAsAFixedCode(string method, string code)
    {
        var audit = new RecordingSecurityAudit(KeyActor);
        using var services = Services(audit);

        await Refused(() => RefuseAsync(method, ReadKey(3), services), McpScopeCallToolFilter.MissingScopeMessage);

        var auditEvent = audit.Single("ada@example.com", "loans", "anything");
        auditEvent.DetailsJson.Should().Be($"{{\"reason\":\"no_execute_scope\",\"method\":\"{code}\"}}");
    }

    [TestCase("initialize")]
    [TestCase("ping")]
    [TestCase("tools/call")]
    public async Task AToolCallTheHandshakeAndPing_LeaveNoEvent(string method)
    {
        // A refused tool call is a row of the MCP audit (McpScopeCallToolFilter), never also a security event.
        var audit = new RecordingSecurityAudit(KeyActor);
        using var services = Services(audit);
        var nextRan = false;

        await InvokeAsync(new JsonRpcRequest { Method = method }, ReadKey(3), services, () => nextRan = true);

        nextRan.Should().BeTrue();
        audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task AnAdmittedCaller_LeavesNoEvent()
    {
        var audit = new RecordingSecurityAudit(KeyActor);
        using var services = Services(audit);
        var nextRan = false;

        await InvokeAsync(new JsonRpcRequest { Method = "tools/list" }, Key(3, "Execute"), services, () => nextRan = true);

        nextRan.Should().BeTrue();
        audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task ARequestRefusedForTheDocumentAudience_IsNotAlsoRecordedAsAScopeRefusal()
    {
        // The caller holds Execute and is served imported documents only: that refusal has its own record
        // (DocumentAudienceRefusals), and none of the scope reasons would be true of it.
        var audit = new RecordingSecurityAudit(KeyActor);
        var narrow = Enum.GetValues<DocumentAudience>().First(x => DocumentAudienceScope.Of(x).DocumentsOnly);
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ISecurityAuditRecorder>(audit)
            .AddSingleton<McpScopeRefusalAuditLimiter>()
            .AddSingleton(Mock.Of<IDocumentAudienceResolver>(x => x.Highest == DocumentAudienceScope.Of(narrow)))
            .BuildServiceProvider();

        await Refused(() => RefuseAsync("resources/list", Key(3, "Execute"), services), McpDocumentAudienceFilter.RefusalMessage);

        audit.Of(SecurityAuditActions.McpRequestRefused).Should().BeEmpty();
    }

    [Test]
    public async Task ARecorderThatFails_DoesNotChangeTheRefusal()
    {
        var recorder = new Mock<ISecurityAuditRecorder>();
        recorder
            .Setup(x => x.RecordAsync(It.IsAny<SecurityAuditEntry>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no trail"));
        var nextRan = false;
        using var services = Services(recorder.Object);

        var act = () => InvokeAsync(new JsonRpcRequest { Method = "tools/list" }, ReadKey(3), services, () => nextRan = true);

        (await act.Should().ThrowAsync<McpProtocolException>())
            .Which.Should().Match<McpProtocolException>(x => x.ErrorCode == McpErrorCode.InvalidRequest && x.Message == McpScopeCallToolFilter.MissingScopeMessage);
        nextRan.Should().BeFalse();
        recorder.Verify(x => x.RecordAsync(It.IsAny<SecurityAuditEntry>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task WithoutALimiter_NothingIsRecorded_AndTheRequestIsStillRefused()
    {
        var audit = new RecordingSecurityAudit(KeyActor);
        using var services = new ServiceCollection().AddLogging().AddSingleton<ISecurityAuditRecorder>(audit).BuildServiceProvider();

        await Refused(() => RefuseAsync("tools/list", ReadKey(3), services), McpScopeCallToolFilter.MissingScopeMessage);

        audit.Events.Should().BeEmpty("an unbounded record is no record");
    }

    [Test]
    public void TheLimiter_TakesOneEventPerCallerReasonAndMethod_AndAtMostItsCap_UntilTheWindowEnds()
    {
        var now = 0L;
        var limiter = new McpScopeRefusalAuditLimiter(() => now);

        limiter.TryAcquire("key:1", "no_execute_scope", "tools_list").Should().BeTrue();
        limiter.TryAcquire("key:1", "no_execute_scope", "tools_list").Should().BeFalse();
        limiter.TryAcquire("key:1", "browser_session", "tools_list").Should().BeTrue();
        limiter.TryAcquire("key:1", "no_execute_scope", "other").Should().BeTrue();

        var taken = Enumerable.Range(2, McpScopeRefusalAuditLimiter.MaxEventsPerWindow + 20)
            .Count(x => limiter.TryAcquire($"key:{x}", "no_execute_scope", "tools_list"));

        taken.Should().Be(McpScopeRefusalAuditLimiter.MaxEventsPerWindow - 3);
        limiter.TryAcquire("key:new", "no_execute_scope", "tools_list").Should().BeFalse("the window is full");

        now = McpScopeRefusalAuditLimiter.WindowMinutes * 60_000L - 1;
        limiter.TryAcquire("key:new", "no_execute_scope", "tools_list").Should().BeFalse();

        now++;
        limiter.TryAcquire("key:1", "no_execute_scope", "tools_list").Should().BeTrue("a new window starts");
        limiter.TryAcquire("key:1", "no_execute_scope", "tools_list").Should().BeFalse();
    }

    [Test]
    public void AddBeaconMcp_RegistersOneLimiterForTheProcess()
    {
        var registration = new ServiceCollection();
        registration.AddLogging();
        Beacon.MCP.ServiceConfiguration.AddBeaconMcp(registration);

        registration.Should().ContainSingle(x => x.ServiceType == typeof(McpScopeRefusalAuditLimiter))
            .Which.Lifetime.Should().Be(ServiceLifetime.Singleton);
    }

    [Test]
    public async Task OverTheRealServer_ARefusedToolList_IsRecordedOnce_AndARefusedToolCallOnlyInTheMcpAudit()
    {
        var audit = new RecordingSecurityAudit();
        var caller = new McpCaller(McpCallerKind.System, "reporting", HostEndpointTestHost.CallerHash, null, [HostEndpointTestHost.ProjectId], McpCallerScope.Read, [HostEndpointTestClaims.Permission(HostEndpointTestHost.ViewThings)]);
        await using var host = await HostEndpointTestHost.StartAsync(
            withMcpServer: true,
            services: x => x.AddScoped(y => audit.For(y.GetRequiredService<IBeaconActorAccessor>())),
            beforeMcp: x => x.Use(async (context, next) =>
            {
                context.User = HostEndpointTestHost.McpPrincipal(caller);
                context.Items[typeof(McpCaller)] = caller;
                await next(context);
            }));
        await using var client = await ConnectAsync(host);

        var first = async () => await client.ListToolsAsync();
        var second = async () => await client.ListToolsAsync();
        (await first.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("Execute scope");
        (await second.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("Execute scope");
        var call = await client.CallToolAsync("api_thing_by_id", new Dictionary<string, object?> { ["id"] = 3 });

        call.IsError.Should().BeTrue();
        host.AuditLogs.Should().ContainSingle().Which.Tool.Should().Be("api_thing_by_id");
        var listed = audit.Events
            .Where(x => x.DetailsJson == "{\"reason\":\"no_execute_scope\",\"method\":\"tools_list\"}")
            .Should().ContainSingle("two refused tools/list requests of one caller are one event").Subject;
        listed.Action.Should().Be(SecurityAuditActions.McpRequestRefused);
        listed.Outcome.Should().Be(SecurityAuditOutcomes.Refused);
        audit.Events.Should().OnlyContain(x => x.Action == SecurityAuditActions.McpRequestRefused, "the refused tool call is no security event");
        foreach (var auditEvent in audit.Events)
        {
            SecurityAuditTestKit.AssertNoPii(auditEvent, "reporting", "ada@example.com", "Ada Lovelace", "api_thing_by_id");
        }
    }

    private static ClaimsPrincipal ReadKey(int apiKeyId)
    {
        return Key(apiKeyId, "Read");
    }

    private static ClaimsPrincipal Key(int apiKeyId, string scope)
    {
        Claim[] claims =
        [
            new(ClaimTypes.NameIdentifier, "7"),
            new(McpCallerClaimTypes.AuthMethod, "api_key"),
            new(McpCallerClaimTypes.ApiKeyId, apiKeyId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(McpCallerClaimTypes.Scope, scope)
        ];

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "ApiKey"));
    }

    private static ServiceProvider Services(ISecurityAuditRecorder recorder)
    {
        return new ServiceCollection()
            .AddLogging()
            .AddSingleton(recorder)
            .AddSingleton<McpScopeRefusalAuditLimiter>()
            .BuildServiceProvider();
    }

    private static Task RefuseAsync(string method, ClaimsPrincipal? user, IServiceProvider services)
    {
        return InvokeAsync(new JsonRpcRequest { Method = method }, user, services, () => throw new InvalidOperationException("A refused request reached the next handler."));
    }

    private static async Task Refused(Func<Task> act, string message)
    {
        (await act.Should().ThrowAsync<McpProtocolException>()).Which.Message.Should().Be(message);
    }

    private static async Task InvokeAsync(JsonRpcMessage message, ClaimsPrincipal? user, IServiceProvider services, Action onNext)
    {
        var handler = McpScopeMessageFilter.Create()((_, _) =>
        {
            onNext();
            return Task.CompletedTask;
        });
        var context = new MessageContext(Mock.Of<McpServer>(), message) { Services = services, User = user };

        await handler(context, CancellationToken.None);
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
}
