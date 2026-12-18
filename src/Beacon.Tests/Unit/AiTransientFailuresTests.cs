using System.Net;
using Beacon.AI.Services.Ai.AiActor;
using Beacon.Core.Exceptions;
using Beacon.Core.Models;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Npgsql;

namespace Beacon.Tests.Unit;

/// <summary>
/// Which failures of an AI actor cycle may pass (the actor stays active) and which stop the actor: decided by type,
/// status and driver code, never by message.
/// </summary>
[TestFixture]
public class AiTransientFailuresTests
{
    private static IEnumerable<TestCaseData> Transient()
    {
        yield return new TestCaseData(new LlmQueueSaturatedException()).SetName("{m}(queue saturated)");
        yield return new TestCaseData(new LlmQueueSaturatedException(new LlmTransientException("x"))).SetName("{m}(queue saturated on a retry)");
        yield return new TestCaseData(new LlmTransientException("x", TimeSpan.FromSeconds(3))).SetName("{m}(provider transient)");
        yield return new TestCaseData(new LlmProviderRetiredException("x")).SetName("{m}(provider replaced twice while waiting)");
        yield return new TestCaseData(new HttpRequestException("x", null, HttpStatusCode.RequestTimeout)).SetName("{m}(HTTP 408)");
        yield return new TestCaseData(new HttpRequestException("x", null, HttpStatusCode.TooManyRequests)).SetName("{m}(HTTP 429)");
        yield return new TestCaseData(new HttpRequestException("x", null, HttpStatusCode.InternalServerError)).SetName("{m}(HTTP 500)");
        yield return new TestCaseData(new HttpRequestException("x", null, (HttpStatusCode)529)).SetName("{m}(HTTP 529)");
        yield return new TestCaseData(new HttpRequestException("x")).SetName("{m}(HTTP without a status)");
        yield return new TestCaseData(new TimeoutException("x")).SetName("{m}(timeout)");
        yield return new TestCaseData(new TaskCanceledException("x")).SetName("{m}(the client's own deadline)");
        yield return new TestCaseData(new AiServiceException("x", new HttpRequestException("x"))).SetName("{m}(provider could not be reached)");
        yield return new TestCaseData(new AiServiceException("x", new IOException("x"))).SetName("{m}(provider connection broke)");
        yield return new TestCaseData(new AiServiceException("x", new TaskCanceledException("x"))).SetName("{m}(provider did not answer in time)");
        yield return new TestCaseData(new DbUpdateException("x", new PostgresException("x", "ERROR", "ERROR", "40001"))).SetName("{m}(serialization conflict)");
        yield return new TestCaseData(new DbUpdateException("x", new PostgresException("x", "ERROR", "ERROR", "53300"))).SetName("{m}(too many connections)");
    }

    private static IEnumerable<TestCaseData> Permanent()
    {
        yield return new TestCaseData(new InvalidOperationException("timeout while unreachable")).SetName("{m}(business rule, whatever its message)");
        yield return new TestCaseData(new BeaconException("x")).SetName("{m}(domain error)");
        yield return new TestCaseData(new AiServiceException("x")).SetName("{m}(provider refused)");
        yield return new TestCaseData(new AiServiceException("x", new System.Text.Json.JsonException("x"))).SetName("{m}(unreadable response)");
        yield return new TestCaseData(new AiServiceException("x", new HttpRequestException("x", null, HttpStatusCode.BadRequest))).SetName("{m}(provider answered 400)");
        yield return new TestCaseData(new HttpRequestException("x", null, HttpStatusCode.Unauthorized)).SetName("{m}(HTTP 401)");
        yield return new TestCaseData(new HttpRequestException("x", null, HttpStatusCode.NotFound)).SetName("{m}(HTTP 404)");
        yield return new TestCaseData(new DbUpdateException("x", new PostgresException("x", "ERROR", "ERROR", "23505"))).SetName("{m}(unique violation)");
        yield return new TestCaseData(new DbUpdateException("x", new PostgresException("x", "ERROR", "ERROR", "42P01"))).SetName("{m}(missing table)");
    }

    [TestCaseSource(nameof(Transient))]
    public void IsTransient_AFailureThatMayPass_IsTransient(Exception failure)
    {
        AiTransientFailures.IsTransient(failure).Should().BeTrue();
    }

    [TestCaseSource(nameof(Permanent))]
    public void IsTransient_AnyOtherFailure_IsNot(Exception failure)
    {
        AiTransientFailures.IsTransient(failure).Should().BeFalse();
    }
}
