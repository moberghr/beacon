using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.Data.Entities.DataQuality;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.DataQuality.CreateDataContract;
using Beacon.Core.Handlers.DataQuality.DeleteDataContract;
using Beacon.Core.Handlers.DataQuality.UpdateDataContract;
using Beacon.Core.Models.DataQuality;
using Beacon.Core.Worker;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.ChangeGovernance;
using Beacon.Tests.Unit.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.DataQuality;

/// <summary>
/// A data contract's schedule and its recurring job: the cron is a five-field expression on every save and fires no more
/// often than the deployment's minimum interval on create and when an update changes it (a contract stored with a faster
/// one stays editable); a contract whose job cannot be registered after its create is archived again; a delete removes the
/// job only after the archive is saved; and recipients that do not exist are refused, not dropped.
/// </summary>
[TestFixture]
public class DataContractScheduleTests
{
    private const string Ada = "ext-ada";
    private const int AdaId = 7;

    private Mock<IBeaconScheduler> _scheduler = null!;

    [SetUp]
    public void SetUp()
    {
        _scheduler = new Mock<IBeaconScheduler>();
    }

    [TestCase("not a cron", "*five fields*")]
    [TestCase("0 */10 * * * *", "*five fields*")]
    [TestCase("* * * * *", "*every 5 minutes*Beacon:Subscriptions:MinIntervalMinutes*")]
    public async Task Create_RefusesAnInvalidOrTooFrequentSchedule_AndStoresNothing(string cron, string message)
    {
        var store = new ChangeApprovalStore();

        var act = () => CreateHandler(store).HandleAsync(CreateCommand(cron), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(message);
        store.SaveCount.Should().Be(0);
        store.Saved.OfType<DataContract>().Should().BeEmpty();
        _scheduler.Verify(x => x.AddOrUpdateDataQualityJob(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Test]
    public async Task Create_KeepsAScheduleAtTheMinimum()
    {
        var store = new ChangeApprovalStore();

        await CreateHandler(store).HandleAsync(CreateCommand("*/5 * * * *"), CancellationToken.None);

        store.Saved.OfType<DataContract>().Should().ContainSingle().Which.CronExpression.Should().Be("*/5 * * * *");
    }

    [TestCase("* * * * *", "*every 5 minutes*")]
    [TestCase("not a cron", "*five fields*")]
    public async Task Update_RefusesAChangedScheduleThatIsInvalidOrTooFrequent_AndSavesNothing(string cron, string message)
    {
        var store = new ChangeApprovalStore();
        var contract = store.AddContract(ChangeApprovalStore.Volume());
        contract.OwnerUserId = Ada;

        var act = () => UpdateHandler(store).HandleAsync(UpdateCommand(contract.Id, cron, "renamed"), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(message);
        store.SaveCount.Should().Be(0);
        contract.CronExpression.Should().Be("0 * * * *");
        contract.Name.Should().Be("orders contract");
        _scheduler.Verify(x => x.AddOrUpdateDataQualityJob(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    // As for subscriptions: the minimum interval holds for a changed schedule only, so a contract stored with a faster one
    // can still be renamed or disabled.
    [Test]
    public async Task Update_KeepingAStoredFastSchedule_IsAccepted()
    {
        var store = new ChangeApprovalStore();
        var contract = store.AddContract(ChangeApprovalStore.Volume());
        contract.OwnerUserId = Ada;
        contract.CronExpression = "* * * * *";

        await UpdateHandler(store).HandleAsync(UpdateCommand(contract.Id, "* * * * *", "renamed"), CancellationToken.None);

        contract.Name.Should().Be("renamed");
        contract.CronExpression.Should().Be("* * * * *");
        store.SaveCount.Should().Be(1);
    }

    [Test]
    public async Task Create_WhenTheJobCannotBeRegistered_ArchivesTheContract_AndRethrows()
    {
        var store = new ChangeApprovalStore();
        _scheduler
            .Setup(x => x.AddOrUpdateDataQualityJob(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(new InvalidOperationException("scheduler storage unreachable"));

        var act = () => CreateHandler(store).HandleAsync(CreateCommand("0 * * * *", isEnabled: true), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("scheduler storage unreachable");
        store.Saved.OfType<DataContract>().Should().ContainSingle()
            .Which.ArchivedTime.Should().NotBeNull("a contract whose job was never registered must not look active");
        store.SaveCount.Should().Be(2, "the create is saved, then the compensating archive");
    }

    [Test]
    public async Task Create_WhenTheJobIsRegistered_LeavesTheContractActive()
    {
        var store = new ChangeApprovalStore();

        var created = await CreateHandler(store).HandleAsync(CreateCommand("0 * * * *", isEnabled: true), CancellationToken.None);

        store.Saved.OfType<DataContract>().Should().ContainSingle().Which.ArchivedTime.Should().BeNull();
        _scheduler.Verify(x => x.AddOrUpdateDataQualityJob(created.DataContractId, "orders contract", "0 * * * *"), Times.Once);
    }

    // The archive is committed first: a failure to remove the job then leaves an archived contract its job finds nothing to
    // run for, never an unscheduled contract whose archive was not saved.
    [Test]
    public async Task Delete_RemovesTheJob_OnlyAfterTheArchiveIsSaved()
    {
        var store = new ChangeApprovalStore();
        var contract = store.AddContract(ChangeApprovalStore.Volume());
        contract.OwnerUserId = Ada;
        var savesBeforeRemove = new List<int>();
        _scheduler
            .Setup(x => x.RemoveDataQualityJob(contract.Id, contract.Name))
            .Callback(() => savesBeforeRemove.Add(store.SaveCount))
            .Returns(Task.CompletedTask);

        await DeleteHandler(store).HandleAsync(new DeleteDataContractCommand(contract.Id), CancellationToken.None);

        savesBeforeRemove.Should().Equal([1], "the job is removed once, after the archive was saved");
        contract.ArchivedTime.Should().NotBeNull();
    }

    [Test]
    public async Task Create_RefusesRecipientsThatDoNotExist_NamingTheirCount_AndStoresNothing()
    {
        var store = new ChangeApprovalStore();
        var known = store.AddRecipient();

        var act = () => CreateHandler(store).HandleAsync(CreateCommand("0 * * * *") with { RecipientIds = [known.Id, 9001, 9002] }, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("2 of the 3 recipients do not exist*");
        store.SaveCount.Should().Be(0);
        store.Saved.OfType<DataContract>().Should().BeEmpty();
    }

    [Test]
    public async Task Update_RefusesRecipientsThatDoNotExist_NamingTheirCount_AndSavesNothing()
    {
        var store = new ChangeApprovalStore();
        var known = store.AddRecipient();
        var contract = store.AddContract(ChangeApprovalStore.Volume());
        contract.OwnerUserId = Ada;

        var act = () => UpdateHandler(store).HandleAsync(UpdateCommand(contract.Id, "0 * * * *", "orders contract") with { RecipientIds = [known.Id, 9001, 9002] }, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("2 of the 3 recipients do not exist*");
        store.SaveCount.Should().Be(0);
        contract.Recipients.Should().BeEmpty();
    }

    [Test]
    public async Task Create_AcceptsARecipientNamedTwice()
    {
        var store = new ChangeApprovalStore();
        var known = store.AddRecipient();

        await CreateHandler(store).HandleAsync(CreateCommand("0 * * * *") with { RecipientIds = [known.Id, known.Id] }, CancellationToken.None);

        store.Saved.OfType<DataContract>().Should().ContainSingle().Which.Recipients.Should().ContainSingle().Which.Should().BeSameAs(known);
    }

    private static IBeaconActorAccessor Caller() => RecordingSecurityAudit.Accessor(RecordingSecurityAudit.User(AdaId, Ada, isAdmin: true));

    private static DataContractRuleData Volume() =>
        new()
        {
            Name = "volume",
            RuleType = DataContractRuleType.Volume,
            Configuration = """{"minRows":1}""",
            IsEnabled = true
        };

    private static CreateDataContractCommand CreateCommand(string cron, bool isEnabled = false) =>
        new(ChangeApprovalStore.Warehouse, "public", "orders", "orders contract", null, cron, isEnabled, false, 80, [Volume()]);

    private static UpdateDataContractCommand UpdateCommand(int contractId, string cron, string name) =>
        new(contractId, ChangeApprovalStore.Warehouse, "public", "orders", name, null, cron, false, false, 80, [Volume()]);

    private CreateDataContractHandler CreateHandler(ChangeApprovalStore store)
    {
        var configuration = new BeaconConfiguration();

        return new(
            store.Factory(),
            _scheduler.Object,
            NotificationTestKit.UserContext(NotificationTestKit.Admin()),
            TestSqlGate.Create(),
            TestConfiguredDatabases.None,
            Caller(),
            configuration,
            TestChangeApprovals.CustomSql(configuration, Caller()),
            new RecordingSecurityAudit());
    }

    private UpdateDataContractHandler UpdateHandler(ChangeApprovalStore store) =>
        new(
            store.Factory(),
            _scheduler.Object,
            NotificationTestKit.UserContext(NotificationTestKit.Admin()),
            TestSqlGate.Create(),
            TestConfiguredDatabases.None,
            Caller(),
            TestChangeApprovals.CustomSql(new BeaconConfiguration(), Caller()),
            new RecordingSecurityAudit(),
            new FakeTimeProvider(),
            NullLogger<UpdateDataContractHandler>.Instance);

    private DeleteDataContractHandler DeleteHandler(ChangeApprovalStore store) =>
        new(
            store.Factory(),
            _scheduler.Object,
            NotificationTestKit.UserContext(NotificationTestKit.Admin()),
            Caller(),
            new RecordingSecurityAudit(),
            new FakeTimeProvider(),
            NullLogger<DeleteDataContractHandler>.Instance);
}
