using System.Security.Claims;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data.Enums;
using Beacon.Core.Mcp;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Worker;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Npgsql;
using NUnit.Framework;

namespace Beacon.Tests.Unit.BackgroundTasks;

/// <summary>
/// A background task's life over the real service and EF Core, without a database (<see cref="SqlCapture"/>, §4.7): the
/// start gives up an abandoned task, records a queued one and hands it to the job runner for the caller; a second start on
/// the same subject is refused by the unique index; the run claims only a queued task and records how it finished, with a
/// failure code and never a message; a host without a job runner runs the task in the request. The starts run on the SQL
/// Server provider: the Npgsql insert batch reads only its own data reader, which the capture cannot stand in for.
/// </summary>
[TestFixture]
public class BackgroundTaskServiceTests
{
    private const int TaskId = 42;
    private const int SubjectId = 9;
    private const int RequestedBy = 5;
    private const string CallerHubId = "ext-7";
    private const string RequesterExternalId = "ext-ana";

    private static readonly DateTimeOffset Now = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Start_RecordsAQueuedTask_HandsItToTheJobRunnerForTheCaller_AndAnswersWithItsJob()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId)
            .ThenRowsAffected(1);
        var scheduler = new Mock<IBeaconScheduler>();
        scheduler.Setup(x => x.EnqueueBackgroundTask(TaskId, CallerHubId)).ReturnsAsync("job-1");
        var executor = new FakeExecutor();

        var ticket = await Service(capture, scheduler.Object, executor).StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, CancellationToken.None);

        ticket.Should().Be(new BackgroundTaskTicket(TaskId, "job-1", BackgroundTaskState.Queued));
        capture.Commands.Should().HaveCount(3);
        capture.Commands[1].Should().Contain("INSERT INTO [beacon].[BackgroundTasks]");
        capture.CommandParameters[1].Values.Should().Contain(
            [(int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, (int)BackgroundTaskState.Queued]);
        capture.Commands[2].Should().Contain("UPDATE [b]");
        capture.Commands[2].Should().Contain("[b].[JobId] = @");
        capture.CommandParameters[2].Values.Should().Contain("job-1");
        executor.Runs.Should().BeEmpty("the job runs it, not the request");
    }

    [Test]
    public async Task Start_GivesUpATaskOfTheKindOnTheSubjectPastItsLimit_First()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(1)
            .ThenRow(TaskId)
            .ThenRowsAffected(1);
        var scheduler = new Mock<IBeaconScheduler>();
        scheduler.Setup(x => x.EnqueueBackgroundTask(TaskId, CallerHubId)).ReturnsAsync("job-1");

        await Service(capture, scheduler.Object, new FakeExecutor()).StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, CancellationToken.None);

        var abandon = capture.Commands[0];
        abandon.Should().Contain("UPDATE [b]");
        abandon.Should().Contain("[b].[Kind] = @");
        abandon.Should().Contain("[b].[SubjectId] = @");
        abandon.Should().Contain("[b].[State] IN (0, 1)");
        abandon.Should().Contain(EfVersionSql.OnSqlServer("COALESCE([b].[HeartbeatTime], [b].[StartedTime], [b].[CreatedTime]) < @"), "a task is given up only that long after its last sign of life");
        abandon.Should().Contain("[b].[JobId] IS NULL", "a queued task the job runner never got is given up sooner");
        capture.CommandParameters[0].Values.Should().Contain(
        [
            BackgroundTaskFailureCodes.Abandoned,
            Now.UtcDateTime - FakeExecutor.Limit,
            Now.UtcDateTime - BackgroundTaskService.LostAfter,
            (int)BackgroundTaskState.Failed
        ]);
    }

    [Test]
    public async Task Start_WhileATaskOfTheKindOnTheSubjectIsQueuedOrRunning_ReturnsNull_AndEnqueuesNothing()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenThrow(new PostgresException("duplicate key", "ERROR", "ERROR", "23505"));
        var scheduler = new Mock<IBeaconScheduler>();

        var ticket = await Service(capture, scheduler.Object, new FakeExecutor()).StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, CancellationToken.None);

        ticket.Should().BeNull();
        scheduler.Verify(x => x.EnqueueBackgroundTask(It.IsAny<int>(), It.IsAny<string?>()), Times.Never);
    }

    [Test]
    public async Task Start_ThatTheJobRunnerRefuses_FailsTheQueuedTask_AndThrows()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId)
            .ThenRowsAffected(1);
        var scheduler = new Mock<IBeaconScheduler>();
        scheduler.Setup(x => x.EnqueueBackgroundTask(TaskId, CallerHubId)).ThrowsAsync(new InvalidOperationException("runner down"));

        var start = () => Service(capture, scheduler.Object, new FakeExecutor()).StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, CancellationToken.None);

        await start.Should().ThrowAsync<InvalidOperationException>();
        capture.Commands[2].Should().Contain("UPDATE [b]");
        capture.CommandParameters[2].Values.Should().Contain(
            [BackgroundTaskFailureCodes.EnqueueFailed, (int)BackgroundTaskState.Queued, (int)BackgroundTaskState.Failed]);
    }

    // One the job runner took all the same has its own outcome, and its own event.
    [TestCase(1, 1)]
    [TestCase(0, 0)]
    public async Task Start_ThatTheJobRunnerRefuses_RecordsItsKindsFailedEvent_OnlyWhenItFailedTheTask(int failed, int events)
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId)
            .ThenRowsAffected(failed);
        var scheduler = new Mock<IBeaconScheduler>();
        scheduler.Setup(x => x.EnqueueBackgroundTask(TaskId, CallerHubId)).ThrowsAsync(new InvalidOperationException("runner down"));
        var setup = new Setup();

        var start = () => Service(capture, scheduler.Object, setup, new FakeExecutor { RecordsFailures = true }).StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, CancellationToken.None);

        await start.Should().ThrowAsync<InvalidOperationException>();
        setup.Audit.Of(SecurityAuditActions.MetadataRefreshed)
            .Select(x => x.DetailsJson)
            .Should().Equal(Enumerable.Repeat("{\"taskId\":42,\"reason\":\"enqueue_failed\"}", events));
    }

    // What fails inside the executor is the executor's to record.
    [TestCase(true, 1)]
    [TestCase(false, 0)]
    public async Task Execute_ATaskThatFailsBeforeItsExecutor_RecordsItsKindsFailedEvent(bool before, int events)
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var failure = new InvalidOperationException("user store at host-a unreachable");
        var setup = new Setup { HasRequest = false, ActorFailure = before ? failure : null };

        var act = () => Service(capture, new Mock<IBeaconScheduler>().Object, setup, new FakeExecutor { RecordsFailures = true, Failure = failure }).ExecuteAsync(TaskId, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        setup.Audit.Of(SecurityAuditActions.MetadataRefreshed)
            .Select(x => x.DetailsJson)
            .Should().Equal(Enumerable.Repeat("{\"taskId\":42,\"reason\":\"failed\"}", events));
    }

    // The event names the project its kind tells; one that cannot be told never costs the event.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Execute_ATaskThatFailsBeforeItsExecutor_NamesItsProject(bool unreadable)
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var setup = new Setup { HasRequest = false, ActorFailure = new InvalidOperationException("user store unreachable") };
        var executor = new FakeExecutor { RecordsFailures = true, Project = () => unreadable ? throw new InvalidOperationException("no database") : 7 };

        var act = () => Service(capture, new Mock<IBeaconScheduler>().Object, setup, executor).ExecuteAsync(TaskId, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        setup.Audit.Of(SecurityAuditActions.MetadataRefreshed)
            .Select(x => x.ProjectId)
            .Should().Equal(unreadable ? null : 7);
    }

    [Test]
    public async Task Start_OnAHostWithoutAJobRunner_RunsTheTaskInTheRequest_AndAnswersHowItFinished()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId)
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1)
            .ThenRowsAffected(0)
            .ThenRow(TaskId, DBNull.Value, (int)BackgroundTaskState.Succeeded, Now.UtcDateTime, Now.UtcDateTime, Now.UtcDateTime, DBNull.Value, 2);
        var executor = new FakeExecutor { Outcome = new BackgroundTaskOutcome(2) };

        var ticket = await Service(capture, new Mock<IBeaconScheduler>().Object, executor)
            .StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, CancellationToken.None);

        ticket.Should().Be(new BackgroundTaskTicket(TaskId, null, BackgroundTaskState.Succeeded));
        executor.Runs.Should().Equal(new BackgroundTaskContext(TaskId, SubjectId, RequestedBy));
    }

    [Test]
    public async Task Start_OnAHostWithoutAJobRunner_ATaskThatFails_AnswersFailed_WithoutThrowing()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId)
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1)
            .ThenRowsAffected(0)
            .ThenRow(TaskId, DBNull.Value, (int)BackgroundTaskState.Failed, Now.UtcDateTime, Now.UtcDateTime, Now.UtcDateTime, BackgroundTaskFailureCodes.Failed, DBNull.Value);
        var executor = new FakeExecutor { Failure = new InvalidOperationException("scan failed") };

        var ticket = await Service(capture, new Mock<IBeaconScheduler>().Object, executor)
            .StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, CancellationToken.None);

        ticket.Should().Be(new BackgroundTaskTicket(TaskId, null, BackgroundTaskState.Failed));
        capture.CommandParameters[4].Values.Should().Contain(BackgroundTaskFailureCodes.Failed);
    }

    [Test]
    public async Task Start_OfAKindWithoutAnExecutor_IsRefused_BeforeAnythingIsWritten()
    {
        var capture = new SqlCapture();

        var start = () => Service(capture, new Mock<IBeaconScheduler>().Object).StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, CancellationToken.None);

        await start.Should().ThrowAsync<InvalidOperationException>();
        capture.Commands.Should().BeEmpty();
    }

    [Test]
    public async Task Execute_ClaimsAQueuedTask_RunsIt_AndRecordsItsSuccessWithTheWarningCount()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var executor = new FakeExecutor { Outcome = new BackgroundTaskOutcome(3) };

        await Service(capture, new Mock<IBeaconScheduler>().Object, executor).ExecuteAsync(TaskId, CancellationToken.None);

        executor.Runs.Should().Equal(new BackgroundTaskContext(TaskId, SubjectId, RequestedBy));
        var claim = capture.Commands[1];
        claim.Should().Contain("b.state = 0", "only a queued task is claimed");
        capture.CommandParameters[1].Values.Should().Contain([(int)BackgroundTaskState.Running, Now.UtcDateTime]);
        capture.CommandParameters[2].Values.Should().Contain([(int)BackgroundTaskState.Running, (int)BackgroundTaskState.Succeeded, 3]);
    }

    [Test]
    public async Task Execute_ATaskNoLongerQueued_IsNotRun()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(0);
        var executor = new FakeExecutor();

        await Service(capture, new Mock<IBeaconScheduler>().Object, executor).ExecuteAsync(TaskId, CancellationToken.None);

        executor.Runs.Should().BeEmpty();
        capture.Commands.Should().HaveCount(2, "nothing is written after a claim that took no task");
    }

    [Test]
    public async Task Execute_ATaskThatDoesNotExist_IsNotRun()
    {
        var capture = new SqlCapture().ThenNoRows();
        var executor = new FakeExecutor();

        await Service(capture, new Mock<IBeaconScheduler>().Object, executor).ExecuteAsync(TaskId, CancellationToken.None);

        executor.Runs.Should().BeEmpty();
        capture.Commands.Should().ContainSingle();
    }

    [TestCaseSource(nameof(Failures))]
    public async Task Execute_AFailure_IsRecordedWithItsCode_AndThrownAgain(Exception failure, string code)
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var executor = new FakeExecutor { Failure = failure };

        var execute = () => Service(capture, new Mock<IBeaconScheduler>().Object, executor).ExecuteAsync(TaskId, CancellationToken.None);

        (await execute.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(failure);
        capture.Commands.Should().HaveCount(3);
        capture.CommandParameters[2].Values.Should().Contain([code, (int)BackgroundTaskState.Running, (int)BackgroundTaskState.Failed]);
        capture.CommandParameters[2].Values.OfType<string>().Should().NotContain(failure.Message, "a failure is stored as a code, never its message");
    }

    [Test]
    public async Task GetStatus_Translates()
    {
        var capture = new SqlCapture().ThenNoRows();

        var status = await Service(capture, new Mock<IBeaconScheduler>().Object).GetStatusAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, TaskId, CancellationToken.None);

        status.Should().BeNull();
        var sql = capture.Commands.Should().ContainSingle().Subject;
        sql.Should().Contain("FROM beacon.background_tasks AS b");
        sql.Should().Contain("b.id = @");
        sql.Should().Contain("b.kind = @");
        sql.Should().Contain("b.subject_id = @");
        sql.Should().Contain("LIMIT 1");
    }

    [Test]
    public async Task GetStatus_Translates_OnSqlServer()
    {
        var capture = SqlCapture.OnSqlServer().ThenNoRows();

        await Service(capture, new Mock<IBeaconScheduler>().Object).GetStatusAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, TaskId, CancellationToken.None);

        var sql = capture.Commands.Should().ContainSingle().Subject;
        sql.Should().Contain("FROM [beacon].[BackgroundTasks] AS [b]");
        sql.Should().Contain("[b].[Id] = @");
        sql.Should().Contain("[b].[Kind] = @");
        sql.Should().Contain("[b].[SubjectId] = @");
    }

    [Test]
    public void FailureCodes_NameTheKnownRefusals_AndNothingElse()
    {
        BackgroundTaskFailureCodes.Of(new OperationCanceledException()).Should().Be(BackgroundTaskFailureCodes.Cancelled);
        BackgroundTaskFailureCodes.Of(new BeaconRateLimitedException("busy")).Should().Be(BackgroundTaskFailureCodes.Busy);
        BackgroundTaskFailureCodes.Of(new DataSourceDisabledException(SubjectId)).Should().Be(BackgroundTaskFailureCodes.DataSourceDisabled);
        BackgroundTaskFailureCodes.Of(new DataSourceTransportException("tls")).Should().Be(BackgroundTaskFailureCodes.InsecureTransport);
        BackgroundTaskFailureCodes.Of(new BeaconNotFoundException("gone")).Should().Be(BackgroundTaskFailureCodes.NotFound);
        BackgroundTaskFailureCodes.Of(new BeaconForbiddenException("no")).Should().Be(BackgroundTaskFailureCodes.Forbidden);
        BackgroundTaskFailureCodes.Of(new InvalidOperationException("anything")).Should().Be(BackgroundTaskFailureCodes.Failed);
    }

    [Test]
    public async Task Start_ForAnApiKeyCaller_NamesNobodyToNotify()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId)
            .ThenRowsAffected(1);
        var scheduler = new Mock<IBeaconScheduler>();
        scheduler.Setup(x => x.EnqueueBackgroundTask(TaskId, It.IsAny<string?>())).ReturnsAsync("job-1");
        var apiKey = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "42"), new Claim(McpCallerClaimTypes.AuthMethod, McpCallerClaimTypes.ApiKeyAuthMethod)],
            McpCallerClaimTypes.ApiKeyAuthenticationType));

        await Service(capture, scheduler.Object, new Setup { Caller = apiKey }, new FakeExecutor())
            .StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, CancellationToken.None);

        scheduler.Verify(x => x.EnqueueBackgroundTask(TaskId, null), Times.Once, "an API key's numeric id is no hub user id");
    }

    [Test]
    public async Task Start_SavesItsAuditEventWithTheTask_BeforeTheJobRunnerHasIt()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId)
            .ThenRowsAffected(1);
        var audit = new RecordingSecurityAudit();
        var recordedAtHandOver = -1;
        var scheduler = new Mock<IBeaconScheduler>();
        scheduler
            .Setup(x => x.EnqueueBackgroundTask(TaskId, CallerHubId))
            .Callback(() => recordedAtHandOver = audit.Events.Count)
            .ReturnsAsync("job-1");

        await Service(capture, scheduler.Object, new Setup { Audit = audit }, new FakeExecutor())
            .StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, StartedEvent, CancellationToken.None);

        recordedAtHandOver.Should().Be(1);
        audit.Ways.Should().Equal("saved");
        audit.Events.Single().DetailsJson.Should().Contain($"\"taskId\":{TaskId}");
    }

    // What the start left for its task is marked with the task's id before the job can run.
    [Test]
    public async Task Start_BindsWhatItsTaskPicksUp_BeforeTheEventAndTheJobRunner()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId)
            .ThenRowsAffected(1);
        var audit = new RecordingSecurityAudit();
        var steps = new List<string>();
        var scheduler = new Mock<IBeaconScheduler>();
        scheduler
            .Setup(x => x.EnqueueBackgroundTask(TaskId, CallerHubId))
            .Callback(() => steps.Add($"handed over with {audit.Events.Count} event"))
            .ReturnsAsync("job-1");

        await Service(capture, scheduler.Object, new Setup { Audit = audit }, new FakeExecutor())
            .StartAsync(
                BackgroundTaskKind.MetadataRefresh,
                SubjectId,
                StartedEvent,
                null,
                (_, taskId, _) =>
                {
                    steps.Add($"bound to {taskId} with {audit.Events.Count} events");

                    return Task.CompletedTask;
                },
                CancellationToken.None);

        steps.Should().Equal($"bound to {TaskId} with 0 events", "handed over with 1 event");
    }

    [Test]
    public async Task Start_WhoseBindFails_HandsNothingOver_AndIsNotOnRecord()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId);
        var audit = new RecordingSecurityAudit();
        var scheduler = new Mock<IBeaconScheduler>();

        var start = () => Service(capture, scheduler.Object, new Setup { Audit = audit }, new FakeExecutor())
            .StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, StartedEvent, null, (_, _, _) => throw new InvalidOperationException("gone"), CancellationToken.None);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("gone");
        audit.Events.Should().BeEmpty();
        scheduler.VerifyNoOtherCalls();
    }

    [Test]
    public async Task Start_ThatIsRefused_IsNotOnRecord()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenThrow(new PostgresException("duplicate key", "ERROR", "ERROR", "23505"));
        var audit = new RecordingSecurityAudit();

        var ticket = await Service(capture, new Mock<IBeaconScheduler>().Object, new Setup { Audit = audit }, new FakeExecutor())
            .StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, StartedEvent, CancellationToken.None);

        ticket.Should().BeNull();
        audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task GetStatus_GivesUpAnAbandonedTaskOfTheSubject_First()
    {
        var capture = new SqlCapture()
            .ThenRowsAffected(1)
            .ThenNoRows();

        await Service(capture, new Mock<IBeaconScheduler>().Object, new FakeExecutor())
            .GetStatusAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, TaskId, CancellationToken.None);

        capture.Commands.Should().HaveCount(2);
        capture.Commands[0].Should().Contain("UPDATE beacon.background_tasks");
        capture.Commands[0].Should().Contain("b.job_id IS NULL");
        capture.CommandParameters[0].Values.Should().Contain([BackgroundTaskFailureCodes.Abandoned, SubjectId]);
    }

    [TestCase(true, Description = "a task of the kind on the subject is still queued or running")]
    [TestCase(false, Description = "none is, or the only one was past its limit and given up")]
    public async Task IsActive_GivesUpTheSubjectsAbandonedTasksFirst_ThenAsksForAQueuedOrRunningOne(bool active)
    {
        var capture = new SqlCapture()
            .ThenRowsAffected(1)
            .ThenRow(active);

        var result = await Service(capture, new Mock<IBeaconScheduler>().Object, new FakeExecutor())
            .IsActiveAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, CancellationToken.None);

        result.Should().Be(active);
        capture.Commands.Should().HaveCount(2);
        capture.Commands[0].Should().Contain("UPDATE beacon.background_tasks", "a task past its limit is given up as a start would");
        capture.CommandParameters[0].Values.Should().Contain(
        [
            BackgroundTaskFailureCodes.Abandoned,
            SubjectId,
            Now.UtcDateTime - FakeExecutor.Limit
        ]);
        var ask = capture.Commands[1];
        ask.Should().Contain("EXISTS");
        ask.Should().Contain("b.kind = @");
        ask.Should().Contain("b.subject_id = @");
        ask.Should().Contain("b.state IN (0, 1)");
        capture.CommandParameters[1].Values.Should().Contain(SubjectId);
    }

    [Test]
    public async Task IsActive_OfAKindWithoutAnExecutor_OnlyAsks()
    {
        var capture = new SqlCapture().ThenRow(true);

        var result = await Service(capture, new Mock<IBeaconScheduler>().Object)
            .IsActiveAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, CancellationToken.None);

        result.Should().BeTrue();
        capture.Commands.Should().ContainSingle().Which.Should().Contain("EXISTS");
    }

    [TestCase(true, Description = "its work ended by its own record")]
    [TestCase(false, Description = "its work still goes on")]
    public async Task GetStatus_AsksAReconcilingExecutor_AndGivesUpARunningTaskWhoseWorkEnded(bool ended)
    {
        var started = Now.UtcDateTime.AddHours(-2);
        var capture = new SqlCapture()
            .ThenRowsAffected(0)
            .ThenRow(TaskId, started, started.AddMinutes(1))
            .ThenRowsAffected(1)
            .ThenNoRows();
        var executor = new ReconcilingExecutor { Ended = ended };

        await Service(capture, new Mock<IBeaconScheduler>().Object, executor)
            .GetStatusAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, TaskId, CancellationToken.None);

        executor.Asked.Should().Equal((SubjectId, started, (DateTime?)started.AddMinutes(1)));
        var givenUp = capture.Commands
            .Skip(2)
            .Any(x => x.Contains("UPDATE beacon.background_tasks"));
        givenUp.Should().Be(ended);
        if (ended)
        {
            capture.CommandParameters[2].Values.Should().Contain([BackgroundTaskFailureCodes.Abandoned, TaskId]);
        }
    }

    [Test]
    public async Task Execute_OffARequest_RunsAsTheUserWhoStartedIt()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var setup = new Setup { HasRequest = false };
        var executor = new FakeExecutor();

        await Service(capture, new Mock<IBeaconScheduler>().Object, setup, executor).ExecuteAsync(TaskId, CancellationToken.None);

        setup.RunAs.Verify(x => x.RunAs(RequesterExternalId), Times.Once);
        executor.Runs.Should().ContainSingle();
        executor.Discarded.Should().BeEmpty("the executor cleans up after itself");
        capture.Commands[0].Should().Contain("FROM beacon.users");
    }

    [Test]
    public async Task Execute_InARequest_RunsAsTheRequestsCaller()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var setup = new Setup();

        await Service(capture, new Mock<IBeaconScheduler>().Object, setup, new FakeExecutor()).ExecuteAsync(TaskId, CancellationToken.None);

        setup.RunAs.Verify(x => x.RunAs(It.IsAny<string?>()), Times.Never);
    }

    [Test]
    public async Task Execute_OffARequest_WhenTheUserWhoStartedItIsGone_IsSkipped_WithoutRunning()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, DBNull.Value)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var setup = new Setup { HasRequest = false };
        var executor = new FakeExecutor();

        await Service(capture, new Mock<IBeaconScheduler>().Object, setup, executor).ExecuteAsync(TaskId, CancellationToken.None);

        executor.Runs.Should().BeEmpty();
        executor.Discarded.Should().Equal(TaskId);
        setup.RunAs.Verify(x => x.RunAs(It.IsAny<string?>()), Times.Never);
        capture.CommandParameters[2].Values.Should().Contain(
            [BackgroundTaskFailureCodes.Forbidden, (int)BackgroundTaskState.Running, (int)BackgroundTaskState.Skipped]);
    }

    [Test]
    public async Task Execute_OffARequest_ATaskWithoutAStoredRequester_KeepsTheJobsScope()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, DBNull.Value, DBNull.Value)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var setup = new Setup { HasRequest = false };
        var executor = new FakeExecutor();

        await Service(capture, new Mock<IBeaconScheduler>().Object, setup, executor).ExecuteAsync(TaskId, CancellationToken.None);

        setup.RunAs.Verify(x => x.RunAs(It.IsAny<string?>()), Times.Never);
        executor.Runs.Should().Equal(new BackgroundTaskContext(TaskId, SubjectId, null));
    }

    [Test]
    public async Task Execute_ATaskThatRanNothing_IsRecordedAsSkippedWithItsCode_WithoutThrowing()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var executor = new FakeExecutor { Outcome = BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.Busy) };

        await Service(capture, new Mock<IBeaconScheduler>().Object, executor).ExecuteAsync(TaskId, CancellationToken.None);

        capture.CommandParameters[2].Values.Should().Contain(
            [BackgroundTaskFailureCodes.Busy, (int)BackgroundTaskState.Running, (int)BackgroundTaskState.Skipped]);
    }

    [Test]
    public async Task Execute_OffARequest_WhenTheRequesterNowResolvesToAnotherStoredUser_IsSkipped_WithoutRunning()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var setup = new Setup { HasRequest = false, ActorUserId = 77 };
        var executor = new FakeExecutor();

        await Service(capture, new Mock<IBeaconScheduler>().Object, setup, executor).ExecuteAsync(TaskId, CancellationToken.None);

        executor.Runs.Should().BeEmpty("the task runs as the very user who started it, by Users.Id");
        capture.CommandParameters[2].Values.Should().Contain(
            [BackgroundTaskFailureCodes.Forbidden, (int)BackgroundTaskState.Running, (int)BackgroundTaskState.Skipped]);
    }

    [Test]
    public async Task Execute_OffARequest_InAScopeAlreadySetToTheUserWhoStartedIt_DoesNotSetItAgain_AndRuns()
    {
        // The nightly knowledge source sync sets the creator's scope, then starts the task; without a job runner the task
        // runs in that scope, which refuses a second RunAs.
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var scope = JobScope();
        scope.RunAs(RequesterExternalId);
        var setup = new Setup { HasRequest = false, Scope = scope };
        var executor = new FakeExecutor();

        await Service(capture, new Mock<IBeaconScheduler>().Object, setup, executor).ExecuteAsync(TaskId, CancellationToken.None);

        executor.Runs.Should().ContainSingle();
        scope.OwnerUserId.Should().Be(RequesterExternalId);
        capture.CommandParameters[2].Values.Should().Contain([(int)BackgroundTaskState.Running, (int)BackgroundTaskState.Succeeded]);
    }

    [Test]
    public async Task Execute_OffARequest_InAScopeAlreadySetToAnotherUser_IsSkipped_WithoutRunning()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var scope = JobScope();
        scope.RunAs("ext-other");
        var setup = new Setup { HasRequest = false, Scope = scope, ActorUserId = 77 };
        var executor = new FakeExecutor();

        await Service(capture, new Mock<IBeaconScheduler>().Object, setup, executor).ExecuteAsync(TaskId, CancellationToken.None);

        executor.Runs.Should().BeEmpty("a scope set to someone else never runs another user's task");
        scope.OwnerUserId.Should().Be("ext-other");
        capture.CommandParameters[2].Values.Should().Contain(
            [BackgroundTaskFailureCodes.Forbidden, (int)BackgroundTaskState.Running, (int)BackgroundTaskState.Skipped]);
    }

    [Test]
    public async Task Execute_AFailureAfterTheClaim_BeforeTheExecutorRuns_FailsTheTaskWithItsCode_AndIsThrownAgain()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var setup = new Setup { HasRequest = false, ActorFailure = new InvalidOperationException("user store at host-a unreachable") };
        var executor = new FakeExecutor();

        var act = () => Service(capture, new Mock<IBeaconScheduler>().Object, setup, executor).ExecuteAsync(TaskId, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        executor.Runs.Should().BeEmpty();
        capture.CommandParameters.Should().HaveCount(3, "the claimed task is closed, never left running");
        capture.CommandParameters[2].Values.Should().Contain(
            [BackgroundTaskFailureCodes.Failed, (int)BackgroundTaskState.Running, (int)BackgroundTaskState.Failed]);
        capture.CommandParameters[2].Values.Should().NotContain("user store at host-a unreachable");
    }

    [Test]
    public async Task Execute_ATaskThatRanNothing_RecordsItsKindsSkippedEvent()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, DBNull.Value)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);
        var setup = new Setup { HasRequest = false };

        await Service(capture, new Mock<IBeaconScheduler>().Object, setup, new FakeExecutor { RecordsSkips = true }).ExecuteAsync(TaskId, CancellationToken.None);

        setup.Audit.Of(SecurityAuditActions.MetadataRefreshed).Should().ContainSingle()
            .Which.DetailsJson.Should().Be("{\"taskId\":42,\"reason\":\"forbidden\"}");
    }

    [Test]
    public async Task Execute_ItsOutcome_ReplacesAnAbandonedVerdictGivenWhileItRan_Translates()
    {
        var capture = new SqlCapture()
            .ThenRow((int)BackgroundTaskKind.MetadataRefresh, SubjectId, RequestedBy, RequesterExternalId)
            .ThenRowsAffected(1)
            .ThenRowsAffected(1);

        await Service(capture, new Mock<IBeaconScheduler>().Object, new FakeExecutor()).ExecuteAsync(TaskId, CancellationToken.None);

        capture.Commands[2].Should().Contain(
            $"(b.state = @_8__locals1_from OR (b.state = {(int)BackgroundTaskState.Failed} AND b.failure_code = '{BackgroundTaskFailureCodes.Abandoned}'))");
        capture.CommandParameters[2].Values.Should().Contain([(int)BackgroundTaskState.Running, (int)BackgroundTaskState.Succeeded]);
    }

    [Test]
    public async Task Start_WithAGrant_RecordsWhereThePermissionCameFrom_AndTheStampHash()
    {
        var capture = SqlCapture.OnSqlServer()
            .ThenRowsAffected(0)
            .ThenRow(TaskId)
            .ThenRowsAffected(1);
        var scheduler = new Mock<IBeaconScheduler>();
        scheduler.Setup(x => x.EnqueueBackgroundTask(TaskId, CallerHubId)).ReturnsAsync("job-1");
        var grant = new BackgroundTaskGrant(BackgroundTaskPermissionSources.IdentityProvider, BackgroundTaskRequesterPermissions.StampHash("stamp"));

        await Service(capture, scheduler.Object, new FakeExecutor()).StartAsync(BackgroundTaskKind.MetadataRefresh, SubjectId, null, grant, CancellationToken.None);

        capture.CommandParameters[1].Values.Should().Contain([BackgroundTaskPermissionSources.IdentityProvider, grant.RequesterStampHash]);
        capture.CommandParameters[1].Values.Should().NotContain("stamp");
    }

    [TestCase(1, true)]
    [TestCase(0, false)]
    public async Task Heartbeat_IsWrittenOnlyWhileTheTaskRuns_AndSaysWhetherItStillDoes_Translates(int rows, bool running)
    {
        var capture = new SqlCapture().ThenRowsAffected(rows);

        var beaten = await new BackgroundTaskHeartbeat(capture.Factory(), new FakeTimeProvider(Now)).BeatAsync(TaskId, CancellationToken.None);

        beaten.Should().Be(running);
        capture.Commands.Should().ContainSingle()
            .Which.Should().Contain("UPDATE beacon.background_tasks").And.Contain("heartbeat_time = @")
            .And.Contain($"b.state = {(int)BackgroundTaskState.Running}");
        capture.CommandParameters[0].Values.Should().Contain([TaskId, Now.UtcDateTime]);
    }

    private static SecurityAuditEntry StartedEvent(int taskId)
        => new SecurityAuditEntry(SecurityAuditActions.MetadataRefreshed)
            .On(SecurityAuditResources.DataSource, SubjectId)
            .With(new SecurityAuditDetails().Add("taskId", taskId));

    private static IEnumerable<TestCaseData> Failures()
    {
        yield return new TestCaseData(new DataSourceDisabledException(SubjectId), BackgroundTaskFailureCodes.DataSourceDisabled);
        yield return new TestCaseData(new OperationCanceledException("stopped"), BackgroundTaskFailureCodes.Cancelled);
        yield return new TestCaseData(new InvalidOperationException("connection to host-a failed"), BackgroundTaskFailureCodes.Failed);
    }

    private static BackgroundTaskService Service(SqlCapture capture, IBeaconScheduler scheduler, params IBackgroundTaskExecutor[] executors)
        => Service(capture, scheduler, new Setup(), executors);

    private static BackgroundTaskService Service(SqlCapture capture, IBeaconScheduler scheduler, Setup setup, params IBackgroundTaskExecutor[] executors)
    {
        var actor = new Mock<IBeaconActorAccessor>();
        if (setup.ActorFailure == null)
        {
            actor.Setup(x => x.GetCurrentAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new BeaconActor(RequesterExternalId, false) { BeaconUserId = setup.ActorUserId });
        }
        else
        {
            actor.Setup(x => x.GetCurrentAsync(It.IsAny<CancellationToken>())).ThrowsAsync(setup.ActorFailure);
        }

        var principal = new Mock<IBeaconRequestPrincipal>();
        principal.SetupGet(x => x.HasRequest).Returns(setup.HasRequest);
        principal.SetupGet(x => x.User).Returns(setup.HasRequest ? setup.Caller ?? SessionCaller() : null);

        return new BackgroundTaskService(
            capture.Factory(),
            executors,
            scheduler,
            actor.Object,
            principal.Object,
            setup.Scope ?? setup.RunAs.Object,
            setup.Audit,
            new FakeTimeProvider(Now),
            NullLogger<BackgroundTaskService>.Instance);
    }

    // A job's own scope: no request, so it may run as an owner once.
    private static RunAsScope JobScope()
    {
        var principal = new Mock<IBeaconRequestPrincipal>();
        principal.SetupGet(x => x.HasRequest).Returns(false);

        return new RunAsScope(principal.Object);
    }

    private static ClaimsPrincipal SessionCaller()
        => new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, CallerHubId), new Claim(BeaconClaims.UserId, "another-id")],
            "test"));

    private sealed class Setup
    {
        public bool HasRequest { get; init; } = true;

        public ClaimsPrincipal? Caller { get; init; }

        public Mock<IRunAsScope> RunAs { get; } = new();

        /// <summary>A real run-as scope in place of <see cref="RunAs"/>.</summary>
        public IRunAsScope? Scope { get; init; }

        public RecordingSecurityAudit Audit { get; init; } = new();

        public int? ActorUserId { get; init; } = RequestedBy;

        /// <summary>What resolving the run's caller throws, if anything.</summary>
        public Exception? ActorFailure { get; init; }
    }

    private sealed class FakeExecutor : IBackgroundTaskExecutor
    {
        public static readonly TimeSpan Limit = TimeSpan.FromMinutes(30);

        public List<BackgroundTaskContext> Runs { get; } = [];

        public List<int> Discarded { get; } = [];

        public BackgroundTaskOutcome Outcome { get; init; } = new();

        public Exception? Failure { get; init; }

        public bool RecordsSkips { get; init; }

        public bool RecordsFailures { get; init; }

        public Func<int?> Project { get; init; } = () => null;

        public BackgroundTaskKind Kind => BackgroundTaskKind.MetadataRefresh;

        public TimeSpan AbandonAfter => Limit;

        public Task<int?> ProjectOfAsync(BackgroundTaskContext task) => Task.FromResult(Project());

        public SecurityAuditEntry? SkippedEvent(BackgroundTaskContext task, string code)
            => RecordsSkips ? Event(task, code) : null;

        public SecurityAuditEntry? FailedEvent(BackgroundTaskContext task, string code)
            => RecordsFailures ? Event(task, code) : null;

        public Task<BackgroundTaskOutcome> ExecuteAsync(BackgroundTaskContext task, CancellationToken cancellationToken)
        {
            Runs.Add(task);

            return Failure == null ? Task.FromResult(Outcome) : Task.FromException<BackgroundTaskOutcome>(Failure);
        }

        // Its failure must not keep the task from being closed.
        public Task DiscardAsync(BackgroundTaskContext task)
        {
            Discarded.Add(task.TaskId);

            return Task.FromException(new InvalidOperationException("not deleted"));
        }

        private static SecurityAuditEntry Event(BackgroundTaskContext task, string code)
            => new SecurityAuditEntry(SecurityAuditActions.MetadataRefreshed)
                .On(SecurityAuditResources.DataSource, task.SubjectId)
                .Ending(SecurityAuditOutcomes.Refused)
                .With(new SecurityAuditDetails().Add("taskId", task.TaskId).AddCode("reason", code));
    }

    private sealed class ReconcilingExecutor : IReconcilingBackgroundTaskExecutor
    {
        public bool Ended { get; init; }

        public List<(int SubjectId, DateTime StartedTime, DateTime? HeartbeatTime)> Asked { get; } = [];

        public BackgroundTaskKind Kind => BackgroundTaskKind.MetadataRefresh;

        public TimeSpan AbandonAfter => TimeSpan.FromDays(1);

        public Task<BackgroundTaskOutcome> ExecuteAsync(BackgroundTaskContext task, CancellationToken cancellationToken)
            => Task.FromResult(new BackgroundTaskOutcome());

        public Task<bool> HasEndedAsync(int subjectId, DateTime startedTime, DateTime? heartbeatTime, CancellationToken cancellationToken)
        {
            Asked.Add((subjectId, startedTime, heartbeatTime));

            return Task.FromResult(Ended);
        }
    }
}
