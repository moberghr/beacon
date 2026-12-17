using System.Net;
using Beacon.AI.Services.Ai.AiActor;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.Helpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Npgsql;

namespace Beacon.Tests.Unit;

/// <summary>
/// A cycle that fails: a failure that may pass (a busy queue, a provider that timed out, was unreachable or answered
/// 429/5xx, a database conflict) is recorded on the execution row and leaves the actor active; any other failure fails
/// the actor as before. What is stored and returned is Beacon's wording with the failure's type and code, never the
/// exception's message.
/// </summary>
public partial class AiActorCycleProposeOnlyTests
{
    // Text an exception message could carry from a provider or a database: never stored or returned.
    private const string ExceptionText = "row value 4111-1111-1111-1111 for jane@example.com";

    private static IEnumerable<TestCaseData> TransientFailures()
    {
        yield return new TestCaseData(new LlmQueueSaturatedException()).SetName("{m}(queue saturated)");
        yield return new TestCaseData(new LlmTransientException(ExceptionText)).SetName("{m}(provider transient)");
        yield return new TestCaseData(new HttpRequestException(ExceptionText, null, HttpStatusCode.TooManyRequests)).SetName("{m}(HTTP 429)");
        yield return new TestCaseData(new HttpRequestException(ExceptionText, null, HttpStatusCode.ServiceUnavailable)).SetName("{m}(HTTP 503)");
        yield return new TestCaseData(new HttpRequestException(ExceptionText)).SetName("{m}(no HTTP status)");
        yield return new TestCaseData(new TimeoutException(ExceptionText)).SetName("{m}(timeout)");
        yield return new TestCaseData(new AiServiceException(ExceptionText, new HttpRequestException(ExceptionText))).SetName("{m}(provider unreachable)");
        yield return new TestCaseData(new AiServiceException(ExceptionText, new TaskCanceledException(ExceptionText))).SetName("{m}(provider did not answer in time)");
        yield return new TestCaseData(SerializationFailure()).SetName("{m}(database serialization conflict)");
    }

    private static IEnumerable<TestCaseData> PermanentFailures()
    {
        yield return new TestCaseData(new InvalidOperationException(ExceptionText)).SetName("{m}(business rule)");
        yield return new TestCaseData(new AiServiceException(ExceptionText)).SetName("{m}(provider refused)");
        yield return new TestCaseData(new HttpRequestException(ExceptionText, null, HttpStatusCode.Unauthorized)).SetName("{m}(HTTP 401)");
        yield return new TestCaseData(new DbUpdateException(ExceptionText, new PostgresException(ExceptionText, "ERROR", "ERROR", "23505"))).SetName("{m}(unique violation)");
    }

    [TestCaseSource(nameof(TransientFailures))]
    public async Task ExecuteThinkCycleAsync_AFailureThatMayPass_IsRecordedOnTheExecution_AndLeavesTheActorActive(Exception failure)
    {
        var actor = SeedActor();
        var service = BuildService(PlanJson, onLlmCall: () => throw failure);

        var result = await service.ExecuteThinkCycleAsync(ActorId, cancellationToken: CancellationToken.None);

        actor.Status.Should().Be(AiActorStatus.Active);
        actor.LastError.Should().BeNull();
        var execution = _store.Executions.Should().ContainSingle().Subject;
        execution.Phase.Should().Be(AiActorExecutionPhase.Failed);
        execution.CompletedAt.Should().NotBeNull();
        execution.ErrorMessage.Should().Be(AiActorService.TransientCycleFailureMessage(failure));
        execution.ErrorMessage.Should().Contain(FailureCodes.Describe(failure)).And.NotContain(ExceptionText);
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(execution.ErrorMessage);
    }

    [TestCaseSource(nameof(PermanentFailures))]
    public async Task ExecuteThinkCycleAsync_AnyOtherFailure_FailsTheActor_WithTheFailuresCodeOnly(Exception failure)
    {
        var actor = SeedActor();
        var service = BuildService(PlanJson, onLlmCall: () => throw failure);

        var result = await service.ExecuteThinkCycleAsync(ActorId, cancellationToken: CancellationToken.None);

        actor.Status.Should().Be(AiActorStatus.Failed);
        actor.LastError.Should().Be(AiActorService.CycleFailureMessage(failure));
        actor.LastError.Should().Contain(FailureCodes.Describe(failure)).And.NotContain(ExceptionText);
        var execution = _store.Executions.Should().ContainSingle().Subject;
        execution.Phase.Should().Be(AiActorExecutionPhase.Failed);
        execution.ErrorMessage.Should().Be(actor.LastError);
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(actor.LastError);
    }

    [Test]
    public async Task RefineActorAsync_AFailure_StoresAndReturnsTheFailuresCodeOnly()
    {
        var actor = SeedActor();
        var failure = new InvalidOperationException(ExceptionText);
        var service = BuildService(PlanJson, onLlmCall: () => throw failure);

        var result = await service.RefineActorAsync(ActorId, Feedback, CancellationToken.None);

        var execution = _store.Executions.Should().ContainSingle().Subject;
        execution.Phase.Should().Be(AiActorExecutionPhase.Failed);
        execution.ErrorMessage.Should().Be(AiActorService.RefinementFailureMessage(failure));
        execution.ErrorMessage.Should().Contain(FailureCodes.Describe(failure)).And.NotContain(ExceptionText);
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(execution.ErrorMessage);
        actor.Status.Should().Be(AiActorStatus.Active);
    }

    [Test]
    public async Task CreateActorAsync_AFailedInitialSetup_StoresTheFailuresCodeOnly()
    {
        var failure = new InvalidOperationException(ExceptionText);
        var service = BuildService(PlanJson, onLlmCall: () => throw failure);

        var actor = await CreateActorAsync(service, requiresApproval: true);

        actor.Status.Should().Be(AiActorStatus.Failed);
        actor.LastError.Should().Be(AiActorService.SetupFailureMessage(failure));
        actor.LastError.Should().Contain(FailureCodes.Describe(failure)).And.NotContain(ExceptionText);
        var execution = _store.Executions.Should().ContainSingle().Subject;
        execution.Phase.Should().Be(AiActorExecutionPhase.Failed);
        execution.ErrorMessage.Should().Be(actor.LastError);
    }
}
