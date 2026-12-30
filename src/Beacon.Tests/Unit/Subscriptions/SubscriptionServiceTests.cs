using Beacon.Core;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Base;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.Subscriptions;
using Beacon.Core.Models;
using Beacon.Core.Models.Anomaly;
using Beacon.Core.Models.Recipients;
using Beacon.Core.Models.Subscriptions;
using Beacon.Core.Services;
using Beacon.Core.Worker;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.Subscriptions;

/// <summary>
/// What <see cref="SubscriptionService"/> stores with a subscription: its anomaly settings in the subscription's own save
/// (one unit of work, not a second save through the anomaly service), only when they are in range; only recipients that
/// exist (an unknown one is refused with the count, never dropped); and, on the retired update, the parameters its query's
/// steps declare. Contexts are recording doubles (§4.7).
/// </summary>
[TestFixture]
public class SubscriptionServiceTests
{
    private const int QueryId = 3;
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 13, 37, 0, TimeSpan.Zero);

    private Mock<IBeaconScheduler> _scheduler = null!;
    private Mock<IAnomalyDetectionService> _anomaly = null!;

    [SetUp]
    public void SetUp()
    {
        _scheduler = new Mock<IBeaconScheduler>();
        _anomaly = new Mock<IAnomalyDetectionService>(MockBehavior.Strict);
    }

    [Test]
    public async Task CreatingASubscriptionWithAnomalySettings_SavesBothInOneSave()
    {
        var store = new SubscriptionStore();
        var data = NewSubscription();
        data.AnomalyConfig = Anomaly(lookbackDays: 30, minimumDataPoints: 7);

        (await Service(store).CreateSubscription(data, CancellationToken.None)).Success.Should().BeTrue();

        store.SaveCount.Should().Be(1, "the subscription and its anomaly settings commit together");
        var subscription = store.Saved.OfType<Subscription>().Should().ContainSingle().Subject;
        var config = store.Saved.OfType<AnomalyConfig>().Should().ContainSingle().Subject;
        config.Subscription.Should().BeSameAs(subscription);
        config.Should().BeEquivalentTo(
            new
            {
                Enabled = true,
                DetectionMethod = AnomalyDetectionMethod.IQR,
                Sensitivity = AnomalySensitivity.High,
                LookbackDays = 30,
                MinimumDataPoints = 7,
                AlertOnIncrease = true,
                AlertOnDecrease = false
            },
            x => x.ExcludingMissingMembers());
        _anomaly.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CreatingASubscriptionWithoutAnomalySettings_StoresNone()
    {
        var store = new SubscriptionStore();

        (await Service(store).CreateSubscription(NewSubscription(), CancellationToken.None)).Success.Should().BeTrue();

        store.Saved.OfType<AnomalyConfig>().Should().BeEmpty();
        store.SaveCount.Should().Be(1);
    }

    [TestCase(0, 7, "*between 1 and 365 days*")]
    [TestCase(366, 7, "*between 1 and 365 days*")]
    [TestCase(30, 0, "*at least 1 data point*")]
    [TestCase(30, -4, "*at least 1 data point*")]
    public async Task OutOfRangeAnomalySettings_AreRefused_AndNothingIsSaved(int lookbackDays, int minimumDataPoints, string message)
    {
        var store = new SubscriptionStore();
        var data = NewSubscription();
        data.AnomalyConfig = Anomaly(lookbackDays, minimumDataPoints);

        var act = () => Service(store).CreateSubscription(data, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(message);
        store.SaveCount.Should().Be(0);
        store.Saved.Should().BeEmpty();
        _scheduler.Verify(x => x.AddOrUpdate(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [TestCase(1, 1)]
    [TestCase(365, 1)]
    public async Task AnomalySettingsAtTheBounds_AreKept(int lookbackDays, int minimumDataPoints)
    {
        var store = new SubscriptionStore();
        var data = NewSubscription();
        data.AnomalyConfig = Anomaly(lookbackDays, minimumDataPoints);

        await Service(store).CreateSubscription(data, CancellationToken.None);

        store.Saved.OfType<AnomalyConfig>().Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { LookbackDays = lookbackDays, MinimumDataPoints = minimumDataPoints }, x => x.ExcludingMissingMembers());
    }

    [Test]
    public async Task AddingRecipientsThatDoNotExist_IsRefused_NamingTheirCount_AndNothingIsSaved()
    {
        var store = new SubscriptionStore();
        store.Recipients.Add(new Recipient { Id = 41, Name = "ops", Destination = "x" });
        var subscription = store.AddSubscription();

        var act = () => Service(store).AddRecipients(subscription.Id, [41, 9001, 9002], CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("2 of the 3 recipients do not exist*");
        store.SaveCount.Should().Be(0);
    }

    [TestCase(99, 7)]
    [TestCase(7, 99)]
    public async Task AnomalySettingsWithAnUndefinedEnum_AreRefused_NamingTheField(int method, int sensitivity)
    {
        var store = new SubscriptionStore();
        var data = NewSubscription();
        data.AnomalyConfig = Anomaly(30, 7);
        data.AnomalyConfig.DetectionMethod = method == 99 ? (AnomalyDetectionMethod)method : data.AnomalyConfig.DetectionMethod;
        data.AnomalyConfig.Sensitivity = sensitivity == 99 ? (AnomalySensitivity)sensitivity : data.AnomalyConfig.Sensitivity;

        var act = () => Service(store).CreateSubscription(data, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(method == 99 ? "*detection method*" : "*sensitivity*");
        store.SaveCount.Should().Be(0);
    }

    // The anomaly service's own save (its other callers) holds the same ranges.
    [TestCase(0, 7)]
    [TestCase(366, 7)]
    [TestCase(30, 0)]
    public async Task TheAnomalyServicesSave_RefusesOutOfRangeSettings(int lookbackDays, int minimumDataPoints)
    {
        var store = new SubscriptionStore();
        var config = Anomaly(lookbackDays, minimumDataPoints);
        config.SubscriptionId = 37;

        var act = () => new AnomalyDetectionService(store.Factory(), NullLogger<AnomalyDetectionService>.Instance)
            .SaveAnomalyConfigAsync(config, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        store.SaveCount.Should().Be(0);
        store.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task RecipientsThatDoNotExist_AreRefused_NamingTheirCount_AndNothingIsSaved()
    {
        var store = new SubscriptionStore();
        store.Recipients.Add(new Recipient { Id = 41, Name = "ops", Destination = "x" });
        var data = NewSubscription(41, 77, 78);
        data.CreateTasks = false;

        var act = () => Service(store).CreateSubscription(data, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("2 of the 3 recipients do not exist*");
        store.SaveCount.Should().Be(0);
        store.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task ARecipientNamedTwice_IsAttachedOnce()
    {
        var store = new SubscriptionStore();
        var ops = new Recipient { Id = 41, Name = "ops", Destination = "x" };
        store.Recipients.Add(ops);
        var data = NewSubscription(41, 41);
        data.CreateTasks = false;

        await Service(store).CreateSubscription(data, CancellationToken.None);

        store.Saved.OfType<Subscription>().Single().Recipients.Should().Equal(ops);
    }

    [Test]
    public async Task ANullRecipientList_IsRefused_ByTheServiceAndTheHandler()
    {
        var store = new SubscriptionStore();
        var data = NewSubscription();
        data.Recipients = null!;
        var command = new CreateSubscriptionCommand(
            QueryId, "0 8 * * *", null!, null, null, false, false, false, true, NotificationTrigger.Always, null, null, null, null);

        var service = () => Service(store).CreateSubscription(data, CancellationToken.None);
        var handler = () => new CreateSubscriptionHandler(Service(store)).HandleAsync(command, CancellationToken.None);

        await service.Should().ThrowAsync<InvalidOperationException>().WithMessage("*recipient list*");
        await handler.Should().ThrowAsync<InvalidOperationException>().WithMessage("*recipient list*");
        store.Saved.Should().BeEmpty();
    }

    // The retired update validates the parameters against the query's steps, as a create does: before, it read the old
    // query parameter table, found none and cleared what the caller sent.
    [Test]
    public async Task TheRetiredUpdate_KeepsTheParametersTheQueryStepsDeclare()
    {
        var store = new SubscriptionStore();
        store.Steps.Add(StepWithParameter("@from"));
        var subscription = store.AddSubscription();
        var data = NewSubscription();
        data.SubscriptionId = subscription.Id;
        data.Parameters = [new SubscriptionParameterData { QueryPlaceholder = "@from", Value = "42" }];

#pragma warning disable CS0618 // The retired update is still served to hosts until 6.0.
        await Service(store).UpdateSubscription(data, CancellationToken.None);
#pragma warning restore CS0618

        store.Saved.OfType<SubscriptionParameter>().Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { QueryPlaceholder = "@from", Value = "42", SubscriptionId = subscription.Id }, x => x.ExcludingMissingMembers());
    }

    [Test]
    public async Task TheRetiredUpdate_RefusesParametersTheQueryStepsDoNotDeclare()
    {
        var store = new SubscriptionStore();
        store.Steps.Add(StepWithParameter("@from"));
        var subscription = store.AddSubscription();
        var data = NewSubscription();
        data.SubscriptionId = subscription.Id;
        data.Parameters = [new SubscriptionParameterData { QueryPlaceholder = "@to", Value = "42" }];

#pragma warning disable CS0618 // The retired update is still served to hosts until 6.0.
        var act = () => Service(store).UpdateSubscription(data, CancellationToken.None);
#pragma warning restore CS0618

        await act.Should().ThrowAsync<BeaconException>().WithMessage("*Not all requested query parameters*");
        store.SaveCount.Should().Be(0);
    }

    private static SubscriptionData NewSubscription(params int[] recipientIds) =>
        new()
        {
            QueryId = QueryId,
            CronExpression = "0 8 * * *",
            CreateTasks = true,
            Recipients = recipientIds
                .Select(x => new RecipientData { RecipientId = x, Name = string.Empty, Destination = string.Empty })
                .ToList()
        };

    private static AnomalyConfigData Anomaly(int lookbackDays, int minimumDataPoints) =>
        new()
        {
            Enabled = true,
            DetectionMethod = AnomalyDetectionMethod.IQR,
            Sensitivity = AnomalySensitivity.High,
            LookbackDays = lookbackDays,
            MinimumDataPoints = minimumDataPoints,
            AlertOnIncrease = true,
            AlertOnDecrease = false
        };

    private static QueryStep StepWithParameter(string placeholder) =>
        new()
        {
            Id = 11,
            QueryId = QueryId,
            DataSourceId = 1,
            StepOrder = 1,
            SqlValue = "SELECT 1 WHERE 1 = @from",
            Parameters =
            [
                new QueryStepParameter { QueryStepId = 11, Name = "from", Type = ParameterType.Number, Placeholder = placeholder }
            ]
        };

    private SubscriptionService Service(SubscriptionStore store) =>
        new(
            store.Factory(),
            _scheduler.Object,
            _anomaly.Object,
            RecordingSecurityAudit.Accessor(RecordingSecurityAudit.User(3, "ext-ada")),
            new BeaconConfiguration(),
            Options.Create(new QueryExecutionOptions()),
            new RecordingSecurityAudit(),
            new FakeTimeProvider(Now));

    private sealed class SubscriptionStore
    {
        private int _nextId = 500;

        public List<Subscription> Subscriptions { get; } = [];

        public List<Query> Queries { get; } = [new Query { Id = QueryId, Name = "Overdue invoices" }];

        public List<QueryStep> Steps { get; } = [];

        public List<Recipient> Recipients { get; } = [];

        public List<AnomalyConfig> AnomalyConfigs { get; } = [];

        public List<object> Saved { get; } = [];

        public int SaveCount { get; private set; }

        public Subscription AddSubscription()
        {
            var subscription = new Subscription
            {
                Id = _nextId++,
                QueryId = QueryId,
                Query = Queries[0],
                CronExpression = "0 8 * * *",
                Recipients = [],
                Parameters = []
            };
            Subscriptions.Add(subscription);

            return subscription;
        }

        // Subscription parameters are left to EF's own set: an update adds them with AddRange, which it tracks, and the
        // recording context's save records what it tracked as added. The old query parameter table is served empty, as it
        // is stored: nothing writes it any more.
        public IDbContextFactory<BeaconContext> Factory()
        {
            var sets = new Dictionary<Type, object>
            {
                [typeof(Subscription)] = RecordingBeaconContext.MemorySet(Subscriptions, Saved),
                [typeof(Query)] = RecordingBeaconContext.MemorySet(Queries, Saved),
                [typeof(QueryStep)] = RecordingBeaconContext.MemorySet(Steps, Saved),
                [typeof(QueryParameter)] = RecordingBeaconContext.MemorySet(new List<QueryParameter>(), Saved),
                [typeof(Recipient)] = RecordingBeaconContext.MemorySet(Recipients, Saved),
                [typeof(AnomalyConfig)] = RecordingBeaconContext.MemorySet(AnomalyConfigs, Saved)
            };
            var factory = new Mock<IDbContextFactory<BeaconContext>>();
            factory
                .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new RecordingBeaconContext(sets, Saved, onSave: OnSave));

            return factory.Object;
        }

        // A save gives the entities it saved an id, as the database would.
        private void OnSave()
        {
            SaveCount++;
            foreach (var entity in Saved.OfType<BaseEntity>().Where(x => x.Id == 0))
            {
                entity.Id = _nextId++;
            }
        }
    }
}
