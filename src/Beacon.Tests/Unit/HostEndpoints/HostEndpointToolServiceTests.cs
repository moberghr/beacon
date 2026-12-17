using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using Beacon.MCP.HostEndpoints;
using static Beacon.Tests.Unit.HostEndpoints.HostEndpointDispatchTests;

namespace Beacon.Tests.Unit.HostEndpoints;

/// <summary>
/// The tool service's answers where the endpoint's own answer is missing or the call is malformed: a write tool whose call
/// ended without an answer (timed out, cancelled, failed, answered past the size cap) says the change may have been
/// applied, in the result and the audit row alike; <c>call_api</c> refuses a <c>name</c> or <c>arguments</c> of the
/// wrong JSON kind, audited, rather than running the tool without arguments.
/// </summary>
[TestFixture]
public class HostEndpointToolServiceTests
{
    private static int _optionalListCalls;

    private HostEndpointTestHost _host = null!;

    [OneTimeSetUp]
    public async Task StartHost()
    {
        _host = await HostEndpointTestHost.StartAsync(
            [],
            mapDefaultMinimalApis: false,
            configure: x =>
            {
                x.AllowWriteTools = true;
                x.NamedToolLimit = 1;
                x.RequestTimeout = TimeSpan.FromMilliseconds(500);
            },
            map: x =>
            {
                x.MapPost("/minimal/slow-write", async (CancellationToken ct) =>
                    {
                        await Task.Delay(Timeout.Infinite, ct);

                        return Results.Ok();
                    })
                    .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                    .WithBeaconTool("slow_write", "Record something, slowly.", readOnly: false);

                x.MapGet("/minimal/optional-list", (int? limit) =>
                    {
                        Interlocked.Increment(ref _optionalListCalls);

                        return Results.Ok(new { limit });
                    })
                    .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                    .WithBeaconTool("optional_list", "List things, optionally limited.", readOnly: true);
            });
    }

    [OneTimeTearDown]
    public async Task StopHost()
    {
        await _host.DisposeAsync();
    }

    [SetUp]
    public void ClearAudit()
    {
        lock (_host.AuditLogs)
        {
            _host.AuditLogs.Clear();
        }
    }

    [TestCase(nameof(HostEndpointDispatchOutcome.TimedOut), "timed out after 30 s")]
    [TestCase(nameof(HostEndpointDispatchOutcome.ResponseTooLarge), "exceeded the 1024 byte limit")]
    [TestCase(nameof(HostEndpointDispatchOutcome.Failed), "failed with an unexpected error")]
    public void AWriteToolWithoutAnAnswer_SaysTheChangeMayHaveBeenApplied_InTheResultAndTheAudit(string outcome, string reason)
    {
        var dispatch = HostEndpointDispatchResult.Of(Enum.Parse<HostEndpointDispatchOutcome>(outcome));

        var write = HostEndpointToolService.MapResult(_host.Tool("slow_write"), dispatch, 1024, TimeSpan.FromSeconds(30));
        var read = HostEndpointToolService.MapResult(_host.Tool("optional_list"), dispatch, 1024, TimeSpan.FromSeconds(30));

        write.Result.IsError.Should().BeTrue();
        Text(write.Result).Should().Contain(reason).And.EndWith(HostEndpointToolService.WriteOutcomeUnknown);
        write.AuditError.Should().EndWith(HostEndpointToolService.WriteOutcomeUnknown);
        Text(read.Result).Should().Contain(reason).And.NotContain("may have been applied", "a read changes nothing");
        read.AuditError.Should().NotContain("may have been applied");
    }

    [Test]
    public async Task AWriteToolThatTimesOut_SaysTheChangeMayHaveBeenApplied_AndIsAuditedSo()
    {
        var result = await UserService().CallAsync(HostEndpointToolService.CallToolName, Args(new { name = "slow_write" }), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().StartWith("The host endpoint timed out after").And.EndWith(HostEndpointToolService.WriteOutcomeUnknown);
        var row = _host.AuditLogs.Should().ContainSingle().Subject;
        row.Tool.Should().Be("api_slow_write:write");
        row.ErrorMessage.Should().Be(Text(result), "the audit row carries the same wording");
    }

    [Test]
    public async Task AWriteToolCancelledByTheCaller_IsAuditedAsMayHaveBeenApplied()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var call = () => UserService().CallAsync(HostEndpointToolService.CallToolName, Args(new { name = "slow_write" }), cancellation.Token);

        await call.Should().ThrowAsync<OperationCanceledException>();
        var row = _host.AuditLogs.Should().ContainSingle().Subject;
        row.Tool.Should().Be("api_slow_write:write");
        row.ErrorMessage.Should().Be("Cancelled by the caller." + HostEndpointToolService.WriteOutcomeUnknown);
    }

    [TestCase("""{ "name": "optional_list", "arguments": "{\"limit\":1}" }""", "'arguments' must be a JSON object")]
    [TestCase("""{ "name": "optional_list", "arguments": [1] }""", "'arguments' must be a JSON object")]
    [TestCase("""{ "name": "optional_list", "arguments": 1 }""", "'arguments' must be a JSON object")]
    [TestCase("""{ "name": 5, "arguments": { "limit": 1 } }""", "'name' must be a string")]
    public async Task CallApi_RefusesANameOrArgumentsOfTheWrongKind_AndAuditsIt(string json, string expected)
    {
        var calls = Volatile.Read(ref _optionalListCalls);

        var result = await UserService().CallAsync(HostEndpointToolService.CallToolName, Json(json), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().StartWith("Invalid arguments:").And.Contain(expected);
        Volatile.Read(ref _optionalListCalls).Should().Be(calls, "the endpoint never runs without the arguments that were sent");
        var row = _host.AuditLogs.Should().ContainSingle().Subject;
        row.Tool.Should().Be(HostEndpointToolService.CallToolName);
        row.ProjectId.Should().Be(HostEndpointTestHost.ProjectId);
        row.ErrorMessage.Should().Be(Text(result));
    }

    [TestCase("""{ "name": "optional_list", "arguments": { "limit": 3 } }""", 3)]
    [TestCase("""{ "name": "optional_list", "arguments": null }""", null)]
    [TestCase("""{ "name": "optional_list" }""", null)]
    public async Task CallApi_RunsAToolWithObjectNullOrNoArguments(string json, int? limit)
    {
        var result = await UserService().CallAsync(HostEndpointToolService.CallToolName, Json(json), CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        var answered = result.StructuredContent!.Value.GetProperty("limit");
        (answered.ValueKind == System.Text.Json.JsonValueKind.Null ? (int?)null : answered.GetInt32()).Should().Be(limit);
        _host.AuditLogs.Should().ContainSingle().Which.ErrorMessage.Should().BeNull();
    }

    private HostEndpointToolService UserService() =>
        _host.CreateService(HostEndpointTestHost.OuterRequest(
            HostEndpointTestHost.UserCaller(null, HostEndpointTestClaims.Permission(HostEndpointTestHost.ViewThings))));

    private static IDictionary<string, System.Text.Json.JsonElement> Json(string json) =>
        System.Text.Json.JsonDocument.Parse(json).RootElement
            .EnumerateObject()
            .ToDictionary(x => x.Name, x => x.Value.Clone());
}
