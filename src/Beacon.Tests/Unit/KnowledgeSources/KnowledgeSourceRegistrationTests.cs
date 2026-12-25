using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Beacon.Core;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Core.KnowledgeSources.Websites;
using Beacon.Core.PostgreSql;
using Beacon.Core.Worker;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// What <c>AddBeaconServices</c> registers for knowledge sources: the host policy, the sync service, the scheduled sync and
/// the one background task executor of the knowledge source sync kind resolve from the real container, and the lock is off
/// unless the host configures it.
/// </summary>
[TestFixture]
public class KnowledgeSourceRegistrationTests
{
    [Test]
    public void TheRealRegistrations_ResolveTheHostPolicy_TheSyncService_AndTheScheduledSync()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IKnowledgeSourceHostPolicy>().Should().BeOfType<KnowledgeSourceHostPolicy>();
        scope.ServiceProvider.GetRequiredService<IKnowledgeSourceSyncService>().Should().BeOfType<KnowledgeSourceSyncService>();
        scope.ServiceProvider.GetRequiredService<IWebsiteSyncService>().Should().BeOfType<WebsiteSyncService>();
        scope.ServiceProvider.GetRequiredService<WebsiteRequestPacer>().Should().BeSameAs(provider.GetRequiredService<WebsiteRequestPacer>(), "one pace per host for the whole process");
        scope.ServiceProvider.GetRequiredService<IKnowledgeSourceScheduledSync>().Should().BeOfType<KnowledgeSourceScheduledSync>();
        scope.ServiceProvider.GetRequiredService<IConfluenceClient>().Should().BeOfType<ConfluenceClient>();
    }

    // The executor's own dependencies (the actor, the project evaluator) come from the host's pipeline, so the container is
    // read, not asked to build it: exactly one descriptor serves the kind, beside the other kinds' executors.
    [Test]
    public void TheBackgroundTaskExecutors_HaveExactlyOneForTheKnowledgeSourceSync_BesideTheOtherKinds()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Beacon:EncryptionKey"] = TestEncryptionKey.Value })
            .Build();
        services
            .AddBeaconServices(configuration, x => x.AddBeaconScheduler<NoOpScheduler>())
            .UsePostgreSql("Host=localhost;Database=unused;Username=unused;Password=unused");

        var executors = services
            .Where(x => x.ServiceType == typeof(IBackgroundTaskExecutor))
            .Select(x => x.ImplementationType)
            .ToList();

        executors.Should().ContainSingle(x => x == typeof(KnowledgeSourceSyncTaskExecutor));
        executors.Should().ContainSingle(x => x == typeof(DocumentUploadTaskExecutor));
        executors.Should().HaveCountGreaterThan(1, "the other task kinds keep theirs");
        executors.Should().OnlyHaveUniqueItems();
    }

    [Test]
    public void TheLock_IsOffUntilTheHostConfiguresIt_AndNoHostIsAllowed()
    {
        using var provider = BuildProvider();
        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Beacon.Core.Configuration.KnowledgeSourceOptions>>().Value;

        options.Enabled.Should().BeFalse();
        options.AllowedHosts.Should().BeEmpty();
    }

    [Test]
    public void TheLock_FollowsTheConfiguredSection()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Beacon:KnowledgeSources:Enabled"] = "true",
            ["Beacon:KnowledgeSources:AllowedHosts:0"] = "acme.atlassian.net"
        });

        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Beacon.Core.Configuration.KnowledgeSourceOptions>>().Value;

        options.Enabled.Should().BeTrue();
        options.AllowedHosts.Should().Equal("acme.atlassian.net");
    }

    private static ServiceProvider BuildProvider(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?> { ["Beacon:EncryptionKey"] = TestEncryptionKey.Value };
        foreach (var pair in extra ?? [])
        {
            settings[pair.Key] = pair.Value;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        services
            .AddBeaconServices(configuration, x => x.AddBeaconScheduler<NoOpScheduler>())
            .UsePostgreSql("Host=localhost;Database=unused;Username=unused;Password=unused");

        return services.BuildServiceProvider();
    }

    private sealed class NoOpScheduler : IBeaconScheduler
    {
        public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => Task.CompletedTask;

        public Task Remove(int subscriptionId, string subscriptionName) => Task.CompletedTask;
    }
}
