using System.Collections;
using System.Data;
using Beacon.Core;
using Beacon.Core.ChangeApprovals;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.Recipients;
using Beacon.Core.Models;
using Beacon.Core.Models.Recipients;
using Beacon.Core.Notifications;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.ChangeGovernance;
using Beacon.Tests.Unit.Notifications;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using NUnit.Framework;

namespace Beacon.Tests.Unit.Recipients;

/// <summary>
/// Two check-then-write rules with no unique index behind them: a live recipient's name is its own, and a subscription has
/// one open task. The REST handlers and the host-facing recipient service check the name inside the serializable
/// transaction that writes the recipient, with the change approval workflow on or off, and a save that loses a concurrent
/// race is a 409 (the service answers it unsuccessful). The open-task lookup and insert run in a serializable transaction;
/// the run that loses the race tries once more on a fresh context and updates the other run's task.
/// </summary>
[TestFixture]
public class RecipientAndTaskDuplicateTests
{
    private const string Ada = "ext-ada";
    private const string Destination = "https://hooks.example.com/services/ops-path";
    private const int RecipientId = 5;
    private const int SubscriptionId = 1;

    private static readonly RecipientSecretProtector Protector = new(new EncryptionService(TestEncryptionKey.Value));

    // --- recipients: the REST handlers ---------------------------------------------------------------------------

    [TestCase(false)]
    [TestCase(true)]
    public async Task CreateRecipient_ChecksTheNameInsideItsSerializableTransaction(bool workflow)
    {
        var capture = new SqlCapture().ThenScalar(true);

        var act = () => CreateHandler(capture, workflow).HandleAsync(Create("ops hook"), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(RecipientNameRule.TakenMessage("ops hook"));
        capture.Timeline.Should().HaveCount(2);
        capture.Timeline[0].Should().Be(SqlCapture.TransactionBegun);
        ShouldBeTheNameCheck(capture.Timeline[1]);
        capture.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        capture.Commits.Should().Be(0);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CreateRecipient_ThatConflictsWithAConcurrentSave_IsAConflict_AndCommitsNothing(bool workflow)
    {
        var capture = new SqlCapture()
            .ThenScalar(false)
            .ThenThrow(SerializationFailure());

        var act = () => CreateHandler(capture, workflow).HandleAsync(Create("ops hook"), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconConflictException>().WithMessage(RecipientNameRule.ConcurrentChangeMessage);
        capture.Timeline.Should().HaveCount(3);
        capture.Timeline[0].Should().Be(SqlCapture.TransactionBegun);
        ShouldBeTheNameCheck(capture.Timeline[1]);
        capture.Timeline[2].Should().StartWith("INSERT INTO beacon.recipients");
        capture.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        capture.Commits.Should().Be(0);
    }

    // A rename's name check runs after the recipient is read (under the workflow, after its row is taken), in the same
    // serializable transaction.
    [TestCase(false)]
    [TestCase(true)]
    public async Task UpdateRecipient_ChecksTheNameInsideItsSerializableTransaction(bool workflow)
    {
        var capture = new SqlCapture();
        if (workflow)
        {
            capture.ThenRowsAffected(1);
        }

        capture
            .ThenRow(StoredRecipient())
            .ThenScalar(true);

        var act = () => UpdateHandler(capture, workflow).HandleAsync(Update("taken"), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(RecipientNameRule.TakenMessage("taken"));
        var timeline = capture.Timeline;
        timeline[0].Should().Be(SqlCapture.TransactionBegun);
        timeline.Should().HaveCount(workflow ? 4 : 3);
        timeline[^2].Should().StartWith("SELECT").And.Contain("FROM beacon.recipients");
        ShouldBeTheNameCheck(timeline[^1]);
        capture.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        capture.Commits.Should().Be(0);
    }

    [Test]
    public async Task UpdateRecipient_ThatConflictsWithAConcurrentSave_IsAConflict_AndCommitsNothing()
    {
        var capture = new SqlCapture()
            .ThenRow(StoredRecipient())
            .ThenScalar(false)
            .ThenThrow(SerializationFailure());

        var act = () => UpdateHandler(capture, workflow: false).HandleAsync(Update("renamed"), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconConflictException>().WithMessage(RecipientNameRule.ConcurrentChangeMessage);
        capture.Timeline.Should().HaveCount(4);
        ShouldBeTheNameCheck(capture.Timeline[2]);
        capture.Timeline[3].Should().StartWith("UPDATE beacon.recipients");
        capture.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        capture.Commits.Should().Be(0);
    }

    // --- recipients: the host-facing service -----------------------------------------------------------------------

    [TestCase(false)]
    [TestCase(true)]
    public async Task ServiceCreate_WithANameAnotherLiveRecipientHolds_IsUnsuccessful_AndWritesNothing(bool workflow)
    {
        var store = new ChangeApprovalStore();
        store.AddRecipient(Destination);

        var response = await Service(store, workflow).CreateRecipient(Data(null, "ops hook"), CancellationToken.None);

        response.Success.Should().BeFalse();
        response.Message.Should().Be(RecipientNameRule.TakenMessage("ops hook"));
        store.Saved.Should().BeEmpty();
        store.SaveCount.Should().Be(0);
        store.Offline.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        store.Offline.Commits.Should().Be(0);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ServiceUpdate_ToAnotherLiveRecipientsName_IsUnsuccessful_AndWritesNothing(bool workflow)
    {
        var store = new ChangeApprovalStore();
        store.AddRecipient(Destination);
        var other = store.AddRecipient(Destination);
        other.Name = "other hook";

        var response = await Service(store, workflow).UpdateRecipient(Data(other.Id, "ops hook"), CancellationToken.None);

        response.Success.Should().BeFalse();
        response.Message.Should().Be(RecipientNameRule.TakenMessage("ops hook"));
        other.Name.Should().Be("other hook");
        store.SaveCount.Should().Be(0);
        store.Offline.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        store.Offline.Commits.Should().Be(0);
    }

    [Test]
    public async Task ServiceCreate_WithAFreeName_StoresTheRecipient_InOneSerializableCommit()
    {
        var store = new ChangeApprovalStore();

        var response = await Service(store, workflow: false).CreateRecipient(Data(null, "ops hook"), CancellationToken.None);
        store.Commit();

        response.Success.Should().BeTrue();
        store.Recipients.Should().ContainSingle().Which.Name.Should().Be("ops hook");
        store.Offline.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        store.Offline.Commits.Should().Be(1);
    }

    [Test]
    public async Task ServiceCreate_ThatConflictsWithAConcurrentSave_IsUnsuccessful()
    {
        var capture = new SqlCapture()
            .ThenScalar(false)
            .ThenThrow(SerializationFailure());
        var service = new RecipientService(
            capture.Factory(),
            new RecipientSecretEditor(NotificationTestKit.Policy(), Protector),
            TestChangeApprovals.Recipients(Protector),
            TestProjectAccess.Actors(),
            new RecordingSecurityAudit(),
            TimeProvider.System);

        var response = await service.CreateRecipient(Data(null, "ops hook"), CancellationToken.None);

        response.Success.Should().BeFalse();
        response.Message.Should().Be(RecipientNameRule.ConcurrentChangeMessage);
        capture.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        capture.Commits.Should().Be(0);
    }

    // --- open tasks --------------------------------------------------------------------------------------------------

    [Test]
    public async Task CreateOrUpdateTask_ReadsAndInsertsTheOpenTask_InOneSerializableTransaction()
    {
        var tasks = new List<QueryTask>();
        var saved = new List<object>();
        var capture = new SqlCapture();
        var readsSaw = new List<IReadOnlyList<string>>();
        var factory = TaskFactory(tasks, saved, capture, onSave: null, onRead: () => readsSaw.Add(capture.Timeline));

        await TaskService(factory).CreateOrUpdateTask(SubscriptionId, resultCount: 3, CancellationToken.None);

        readsSaw.Should().ContainSingle().Which.Should().Equal([SqlCapture.TransactionBegun], "the lookup runs inside the open transaction");
        saved.OfType<QueryTask>().Should().ContainSingle().Which.LatestResultCount.Should().Be(3);
        capture.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        capture.Timeline.Should().Equal(SqlCapture.TransactionBegun, SqlCapture.TransactionCommitted);
    }

    // A scheduled and a manual run of one subscription: the one whose insert conflicts reads the other run's task on a fresh
    // context and updates it, so the subscription keeps one open task.
    [Test]
    public async Task CreateOrUpdateTask_ThatLosesTheRace_TriesOnceMore_AndUpdatesTheOtherRunsTask()
    {
        var tasks = new List<QueryTask>();
        var saved = new List<object>();
        var capture = new SqlCapture();
        var saves = 0;
        var otherRun = new QueryTask { Id = 9, SubscriptionId = SubscriptionId, LatestResultCount = 2 };
        void OnSave()
        {
            saves++;
            if (saves == 1)
            {
                tasks.Add(otherRun);

                throw new DbUpdateException("conflict", SerializationFailure());
            }
        }

        var factory = TaskFactory(tasks, saved, capture, OnSave);

        var taskId = await TaskService(factory).CreateOrUpdateTask(SubscriptionId, resultCount: 5, CancellationToken.None);

        taskId.Should().Be(otherRun.Id);
        otherRun.LatestResultCount.Should().Be(5);
        tasks.Should().ContainSingle();
        capture.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable, IsolationLevel.Serializable);
        capture.Commits.Should().Be(1, "only the second attempt commits");
        Mock.Get(factory).Verify(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Test]
    public async Task CreateOrUpdateTask_ThatConflictsTwice_GivesUp_AfterOneMoreAttempt()
    {
        var capture = new SqlCapture();
        var factory = TaskFactory([], [], capture, () => throw new DbUpdateException("conflict", SerializationFailure()));

        var act = () => TaskService(factory).CreateOrUpdateTask(SubscriptionId, resultCount: 5, CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<Exception>();
        DbSerializationConflict.IsSerializationConflict(thrown.Which).Should().BeTrue("the second conflict is the run's failure");
        capture.Commits.Should().Be(0);
        Mock.Get(factory).Verify(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    private static PostgresException SerializationFailure() => new("conflict", "ERROR", "ERROR", "40001");

    private static void ShouldBeTheNameCheck(string sql)
    {
        sql.Should().StartWith("SELECT EXISTS").And.Contain("FROM beacon.recipients").And.Contain("r.name = @");
    }

    // The recipient as stored: an ungoverned webhook, with no recorded creator or modifier.
    private static object[] StoredRecipient() =>
    [
        RecipientId,
        DBNull.Value,
        DBNull.Value,
        DBNull.Value,
        DBNull.Value,
        DateTime.UtcNow,
        DBNull.Value,
        Protector.Protect(Destination),
        DBNull.Value,
        DBNull.Value,
        DBNull.Value,
        "ops hook",
        (int)NotificationType.Webhook
    ];

    private static CreateRecipientCommand Create(string name) =>
        new(name, null, Destination, (int)NotificationType.Webhook, null, null);

    private static UpdateRecipientCommand Update(string name) =>
        new(RecipientId, name, null, null, (int)NotificationType.Webhook, null, null);

    private static RecipientData Data(int? recipientId, string name) =>
        new()
        {
            RecipientId = recipientId,
            Name = name,
            Destination = Destination,
            NotificationType = NotificationType.Webhook
        };

    private static BeaconConfiguration Workflow(bool on) => on ? TestChangeApprovals.On() : new BeaconConfiguration();

    private static CreateRecipientHandler CreateHandler(SqlCapture capture, bool workflow) =>
        new(
            capture.Factory(),
            new RecipientSecretEditor(NotificationTestKit.Policy(), Protector),
            TestChangeApprovals.Recipients(Protector, Workflow(workflow), TestChangeApprovals.Caller(Ada)),
            TestProjectAccess.Actors(),
            new RecordingSecurityAudit());

    private static UpdateRecipientHandler UpdateHandler(SqlCapture capture, bool workflow) =>
        new(
            capture.Factory(),
            new RecipientSecretEditor(NotificationTestKit.Policy(), Protector),
            TestProjectAccess.Evaluator(TestProjectAccess.Unrestricted),
            TestProjectAccess.Actors(),
            TestPermissions.Admin,
            TestChangeApprovals.Recipients(Protector, Workflow(workflow), TestChangeApprovals.Caller(Ada)),
            new RecordingSecurityAudit(),
            TimeProvider.System,
            NullLogger<UpdateRecipientHandler>.Instance);

    private static RecipientService Service(ChangeApprovalStore store, bool workflow) =>
        new(
            store.Factory(),
            new RecipientSecretEditor(NotificationTestKit.Policy(), store.Protector),
            TestChangeApprovals.Recipients(store.Protector, Workflow(workflow), TestChangeApprovals.Caller(Ada)),
            TestProjectAccess.Actors(),
            new RecordingSecurityAudit(),
            TimeProvider.System);

    private static TaskService TaskService(IDbContextFactory<BeaconContext> factory) =>
        new(factory, NullLogger<TaskService>.Instance, new RecordingSecurityAudit());

    // A fresh context per call over the same task rows; transactions are stand-ins the capture records. onRead runs each
    // time a query reads the tasks.
    private static IDbContextFactory<BeaconContext> TaskFactory(
        List<QueryTask> tasks,
        List<object> saved,
        SqlCapture capture,
        Action? onSave,
        Action? onRead = null)
    {
        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new RecordingBeaconContext(
                new Dictionary<Type, object>
                {
                    [typeof(QueryTask)] = RecordingBeaconContext.MemorySet(tasks, saved, new ObservedRows<QueryTask>(tasks, onRead))
                },
                saved,
                capture,
                onSave));

        return factory.Object;
    }

    // The rows, noting each time a query starts reading them.
    private sealed class ObservedRows<T>(List<T> rows, Action? onRead) : IEnumerable<T>
    {
        public IEnumerator<T> GetEnumerator()
        {
            onRead?.Invoke();

            return rows.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
