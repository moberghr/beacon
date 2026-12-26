using Beacon.AI;
using Beacon.AI.Services.Ai.AiActor;
using Beacon.AI.Services.Documentation;
using Beacon.Api;
using Beacon.Api.Authentication;
using Beacon.Api.Endpoints;
using Beacon.Connector.SqlServer;
using Beacon.Core;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Notifications;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Core.Services.Retention;
using Beacon.Core.SqlServer;
using Beacon.Core.Worker;
using Beacon.Core.Worker.Hosting;
using Beacon.Gateway;
using Beacon.MCP;
using Beacon.MCP.Discovery;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;
using Warp.Core.Handlers;

namespace Beacon.Tests.Unit.Hosting;

/// <summary>
/// <c>AddBeaconWorker</c>: a process that only runs Beacon's jobs. The job-facing services resolve without Beacon.Api and
/// without a scheduler, the scope rules are those of any off-request code, no web entry point works beside it, and a
/// setting that provably does not match the web host stops the start before any job runs.
/// </summary>
[TestFixture]
public class BeaconWorkerRegistrationTests
{
    private const string OtherKey = "a key the web host does not use";

    // What the docs page "Worker process" lists per job type.
    private static readonly Type[] JobServices =
    [
        typeof(IJobService),
        typeof(IBackgroundTaskService),
        typeof(IImportedDocumentIndexer),
        typeof(IKnowledgeSourceScheduledSync),
        typeof(DatabaseMetadataService),
        typeof(IMcpAuditRetentionService),
        typeof(IExecutionLogRetentionService),
        typeof(ISecurityAuditRetentionService),
        typeof(ISecurityAuditVerificationService),
        typeof(IDataRetentionService),
        typeof(IStoredValueReEncryptionService),
        typeof(IRecipientSecretEncryptionService)
    ];

    private readonly EncryptionService _workerKey = new(TestEncryptionKey.Value);
    private readonly EncryptionService _otherKey = new(OtherKey);
    private LogRecorder _logs = new();

    [SetUp]
    public void SetUp()
    {
        _logs = new LogRecorder();
    }

    [Test]
    public void TheJobServices_ResolveWithoutTheApiAndWithoutAScheduler()
    {
        using var provider = Build(Worker(), validate: true);
        using var scope = provider.CreateScope();

        foreach (var service in JobServices)
        {
            scope.ServiceProvider.GetService(service).Should().NotBeNull($"a job calls {service.Name}");
        }

        provider.GetService<IHttpContextAccessor>().Should().BeNull();
        provider.GetRequiredService<IBeaconRequestPrincipal>().Should().BeOfType<NoRequestPrincipal>();
        var user = scope.ServiceProvider.GetRequiredService<IBeaconUserContext>();
        user.IsAuthenticated.Should().BeFalse();
        user.UserId.Should().BeNull();
        user.Claims.Should().BeEmpty();
    }

    [Test]
    public void WithAi_TheAiJobServicesResolve()
    {
        using var provider = Build(Worker(ai: true));
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<AiActorService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IProjectDocumentationService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IJobService>().Should().NotBeNull();
    }

    [Test]
    public async Task AScope_IsNobodyUntilTheJobHostMarksIt()
    {
        using var provider = Build(Worker());
        using var unmarked = provider.CreateScope();
        using var marked = provider.CreateScope();
        marked.ServiceProvider.GetRequiredService<ISystemWorkScope>().MarkAsSystemWork();

        var nobody = await unmarked.ServiceProvider.GetRequiredService<IBeaconActorAccessor>().GetCurrentAsync(CancellationToken.None);
        var system = await marked.ServiceProvider.GetRequiredService<IBeaconActorAccessor>().GetCurrentAsync(CancellationToken.None);

        nobody.Should().BeSameAs(BeaconActor.Nobody);
        system.Kind.Should().Be(BeaconPrincipalKind.System);
    }

    [Test]
    public async Task WithoutAScheduler_SchedulingIsRefused_AndWorkThatCanRunInPlaceStillDoes()
    {
        using var provider = Build(Worker());
        var scheduler = provider.GetRequiredService<IBeaconScheduler>();
        Func<Task>[] refused =
        [
            () => scheduler.AddOrUpdate(1, "check", "0 * * * *"),
            () => scheduler.Remove(1, "check"),
            () => scheduler.AddOrUpdateDataQualityJob(1, "contract", "0 * * * *"),
            () => scheduler.RemoveDataQualityJob(1, "contract"),
            () => scheduler.EnqueueProjectDocumentation(1, 1, null),
            () => scheduler.EnqueueAiActorThinkCycle(1, 1),
            () => scheduler.EnqueueMcpEval(1)
        ];

        foreach (var call in refused)
        {
            (await call.Should().ThrowAsync<NotSupportedException>()).WithMessage("*AddBeaconWorker*AddBeaconScheduler*");
        }

        (await scheduler.EnqueueBackgroundTask(1, null)).Should().BeNull("the task then runs in the job that started it");
        (await scheduler.EnqueueMetadataRefresh(1)).Should().BeNull();
        (await scheduler.EnqueueDocumentIndexing(1)).Should().BeNull();
        scheduler.IndexesDocumentsInBackground.Should().BeFalse();
    }

    [Test]
    public void AConfiguredScheduler_IsKept()
    {
        using var provider = Build(Worker(configure: x => x.AddBeaconScheduler<HostScheduler>()));

        provider.GetRequiredService<IBeaconScheduler>().Should().BeOfType<HostScheduler>();
    }

    [Test]
    public void WithoutUserManagement_TheRegistrationIsRefused_UnlessAcknowledged()
    {
        var refused = () => Worker(userManagement: false);
        var acknowledged = () => Worker(userManagement: false, settings: new() { [BeaconWorkerHost.AllowWithoutUserManagementKey] = "true" });

        refused.Should().Throw<InvalidOperationException>().WithMessage("*EnableUserManagement*Beacon:Worker:AllowWithoutUserManagement*");
        acknowledged.Should().NotThrow();
    }

    [Test]
    public void TheWebStepsAreRefused()
    {
        var services = Worker(ai: true);
        var configuration = Configuration();
        var builder = new BeaconBuilder(services, configuration) { AiAdded = true };
        Action[] steps =
        [
            () => builder.AddApi(),
            () => builder.AddMcp(),
            () => builder.AddCookieAuth<NoTransformation>(),
            () => builder.AddOidc(),
            () => builder.AddHostUserResolver<IBeaconHostUserResolver>(),
            () => builder.AddMcpOidcCallers(),
            () => services.AddBeaconApiServices(),
            () => services.AddBeaconApiAuthorization(),
            () => services.AddBeaconMcpServices(_ => { }),
            () => services.AddBeaconCookieAuthentication(),
            () => services.AddBeaconJwtAuthentication(_ => { }),
            () => services.AddBeacon(configuration, x => x.AddBeaconScheduler<HostScheduler>())
        ];

        foreach (var step in steps)
        {
            step.Should().Throw<InvalidOperationException>().WithMessage("*AddBeaconWorker*");
        }

        services.Should().NotContain(x => x.ServiceType == typeof(IBeaconHostUserResolver));
    }

    [Test]
    public void AWorkerInAWebApplication_MapsNoneOfBeaconsRoutes()
    {
        var builder = WebApplication.CreateBuilder();
        foreach (var descriptor in Worker())
        {
            builder.Services.Add(descriptor);
        }

        using var app = builder.Build();
        Action[] maps =
        [
            () => app.UseBeaconPipeline(),
            () => app.MapBeacon(),
            () => app.MapBeaconApi(),
            () => app.MapSetupEndpoints("/beacon"),
            () => app.MapLoginEndpoints("/beacon", new BeaconConfiguration()),
            () => app.MapBeaconMcp(),
            () => app.MapMcpDiscovery()
        ];

        foreach (var map in maps)
        {
            map.Should().Throw<InvalidOperationException>().WithMessage("*AddBeaconWorker*");
        }

        ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources
            .SelectMany(x => x.Endpoints)
            .Should()
            .BeEmpty();
    }

    [Test]
    public void BesideAWebHostsRegistration_TheWorkerIsRefused()
    {
        var web = new ServiceCollection();
        web.AddBeacon(Configuration(), x => x.AddBeaconScheduler<HostScheduler>());
        var api = new ServiceCollection();
        api.AddBeaconApiServices();

        foreach (var services in new[] { web, api, Worker() })
        {
            var act = () => services.AddBeaconWorker(Configuration(), x => x.EnableUserManagement());

            act.Should().Throw<InvalidOperationException>();
        }
    }

    [Test]
    public async Task ARequestPrincipalAddedLater_StopsTheStart()
    {
        var services = Worker(new Store());
        services.UseRequestPrincipal<HostPrincipal>();
        using var provider = Build(services);

        var act = () => Startup(provider).StartingAsync(CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*serves no request*");
    }

    [Test]
    public async Task AKeyThatReadsNoStoredValue_StopsTheHost_BeforeTheJobRunnerStarts()
    {
        var store = new Store();
        store.DataSources.Add(DataSource(1, _otherKey.Encrypt("Host=a")));
        store.Settings.Add(Sensitive(2, _otherKey.Encrypt("llm-key")));
        var runner = new JobRunner();
        using var host = Host(store, runner);

        var act = () => host.StartAsync();

        var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
        thrown.WithMessage("None of the 2 stored encrypted values*Beacon:EncryptionKey*");
        thrown.Which.Message.Should().NotContain(TestEncryptionKey.Value);
        runner.Started.Should().BeFalse("no job may run with the wrong key");
    }

    [Test]
    public async Task AMatchingKey_Starts_AndAppliesTheStoredSettings()
    {
        var store = new Store();
        store.DataSources.Add(DataSource(1, _workerKey.Encrypt("Host=a")));
        store.Settings.Add(new AppSetting { Id = 3, Key = "General.BaseUrl", Category = "General", Value = "https://stored.example.test" });
        var runner = new JobRunner();
        using var host = Host(store, runner);

        await host.StartAsync();
        await host.StopAsync();

        runner.Started.Should().BeTrue();
        host.Services.GetRequiredService<BeaconConfiguration>().BaseUrl.Should().Be("https://stored.example.test");
        _logs.Entries.Should().ContainSingle(x => x.EventId == BeaconWorkerStartup.SettingsEvent);
        _logs.Entries.Should().NotContain(x => x.EventId == BeaconWorkerStartup.MismatchEvent || x.EventId == BeaconWorkerStartup.UncheckedEvent);
    }

    [Test]
    public async Task TheWebHostsWholeConfiguration_StartsAWorker()
    {
        // Settings only the web host acts on: the worker is given them as they are and must not refuse them.
        var settings = new Dictionary<string, string?>
        {
            ["Beacon:PublicBaseUrl"] = "https://beacon.example.test",
            ["Beacon:Mcp:Callers:AllowedTenants:0"] = "11111111-1111-1111-1111-111111111111",
            ["Beacon:Mcp:Callers:Users:Enabled"] = "true",
            ["Beacon:Mcp:Callers:Users:RequiredRoles:0"] = "Beacon.User",
            ["Beacon:UserManagement:LocalLogin:Enabled"] = "false",
            ["Beacon:Authentication:Oidc:Enabled"] = "true",
            ["Beacon:Authentication:AdditionalPaths:0"] = "/warp",
            ["Beacon:Authorization:RequireProjectMembership"] = "true",
            ["Beacon:Embed:Enabled"] = "true",
            ["Beacon:Embed:SigningKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ["Beacon:Migrations:Enabled"] = "true",
            ["Beacon:KnowledgeSources:Enabled"] = "true",
            ["Beacon:KnowledgeSources:AllowedHosts:0"] = "wiki.example.test"
        };
        var runner = new JobRunner();
        using var host = Host(new Store(), runner, settings);

        await host.StartAsync();
        await host.StopAsync();

        runner.Started.Should().BeTrue();
    }

    [Test]
    public async Task McpCallersOfAnotherProvider_StartAWorker_WhichValidatesNoToken()
    {
        // The web host needs the bearer validation and Beacon:PublicBaseUrl for these callers; a worker serves none.
        var settings = new Dictionary<string, string?>
        {
            ["Beacon:Mcp:Callers:Oidc:Authority"] = "https://id.example.test",
            ["Beacon:Mcp:Callers:Oidc:Audience"] = "beacon-api",
            ["Beacon:Mcp:Callers:Oidc:RequiredScopes:0"] = "beacon.query",
            ["Beacon:Mcp:Callers:Oidc:AllowedClientIds:0"] = "agent-client",
            ["Beacon:Mcp:Callers:Oidc:RolesClaim"] = "roles",
            ["Beacon:Mcp:Callers:Users:Enabled"] = "true",
            ["Beacon:Mcp:Callers:Users:RequiredRoles:0"] = "Beacon.User"
        };
        var runner = new JobRunner();
        using var host = Host(new Store(), runner, settings);

        await host.StartAsync();
        await host.StopAsync();

        runner.Started.Should().BeTrue();
    }

    [Test]
    public async Task AKeyThatReadsSomeStoredValues_IsAWarningWithCounts()
    {
        var store = new Store();
        store.DataSources.Add(DataSource(1, _workerKey.Encrypt("Host=a")));
        store.DataSources.Add(DataSource(2, _otherKey.Encrypt("Host=b")));
        using var provider = Build(Worker(store));

        await Startup(provider).StartingAsync(CancellationToken.None);

        var entry = _logs.Entries.Should().ContainSingle(x => x.EventId == BeaconWorkerStartup.MismatchEvent).Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().StartWith("1 of 2 stored encrypted values");
    }

    [Test]
    public async Task ChangesWaitingForApproval_WarnAWorkerWithoutTheWorkflow_AndNoOther()
    {
        var store = new Store();
        store.ChangeRequests.Add(new ChangeApprovalRequest { Id = 1, Status = ApprovalStatus.Pending });
        using var off = Build(Worker(store));
        await Startup(off).StartingAsync(CancellationToken.None);
        var warned = _logs.Entries.Count(x => x.EventId == BeaconWorkerStartup.MismatchEvent);

        _logs = new LogRecorder();
        using var on = Build(Worker(store, configure: x => x.EnableApprovalWorkflow()));
        await Startup(on).StartingAsync(CancellationToken.None);

        warned.Should().Be(1);
        _logs.Entries.Should().NotContain(x => x.EventId == BeaconWorkerStartup.MismatchEvent);
    }

    [Test]
    public async Task StoredUsers_WarnAWorkerWithoutUserManagement()
    {
        var store = new Store();
        store.Users.Add(new BeaconUser { Id = 1 });
        using var provider = Build(Worker(store, userManagement: false, settings: new() { [BeaconWorkerHost.AllowWithoutUserManagementKey] = "true" }));

        await Startup(provider).StartingAsync(CancellationToken.None);

        _logs.Entries.Should().ContainSingle(x => x.EventId == BeaconWorkerStartup.MismatchEvent && x.Message.StartsWith("User management is off"));
    }

    [Test]
    public async Task AnUnreachableDatabase_IsAWarning_AndTheWorkerStarts()
    {
        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("server secret-host did not answer"));
        var services = Worker();
        services.Replace(ServiceDescriptor.Singleton(factory.Object));
        using var provider = Build(services);

        await Startup(provider).StartingAsync(CancellationToken.None);

        _logs.Entries.Should().Contain(x => x.EventId == BeaconWorkerStartup.UncheckedEvent && x.Level == LogLevel.Warning);
        _logs.Contains("secret-host").Should().BeFalse("the failure is logged by type only");
    }

    [Test]
    public void WorkerKeySamples_Translate()
    {
        using var npgsql = NpgsqlTestContext.Create();
        using var sqlServer = SqlServerTestContext.Create();

        foreach (var context in new BeaconContext[] { npgsql, sqlServer })
        {
            BeaconWorkerStartup.SampledConnections(context).ToQueryString().Should().Contain("ORDER BY").And.ContainEquivalentOf("archived");
            BeaconWorkerStartup.SampledSettings(context).ToQueryString().Should().Contain("ORDER BY");
        }
    }

    private static BeaconWorkerStartup Startup(IServiceProvider provider)
    {
        return provider
            .GetServices<IHostedService>()
            .OfType<BeaconWorkerStartup>()
            .Single();
    }

    private static IConfiguration Configuration(Dictionary<string, string?>? settings = null)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Beacon:EncryptionKey"] = TestEncryptionKey.Value })
            .AddInMemoryCollection(settings ?? [])
            .Build();
    }

    private IHost Host(Store store, JobRunner runner, Dictionary<string, string?>? settings = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());

        // The runner is registered first: the check must still come before it.
        builder.Services.AddSingleton<IHostedService>(runner);
        foreach (var descriptor in Worker(store, settings: settings))
        {
            builder.Services.Add(descriptor);
        }

        return builder.Build();
    }

    private ServiceCollection Worker(
        Store? store = null,
        bool ai = false,
        bool userManagement = true,
        Action<BeaconConfiguration>? configure = null,
        Dictionary<string, string?>? settings = null)
    {
        var configuration = Configuration(settings);
        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddLogging(x => x.AddProvider(_logs));

        var builder = services.AddBeaconWorker(configuration, x =>
        {
            if (userManagement)
            {
                x.EnableUserManagement();
            }

            configure?.Invoke(x);
        });
        builder.AddSqlServerConnector();
        if (ai)
        {
            builder.AddAI();
        }

        builder.UseSqlServer("Server=localhost;Database=unused;Trusted_Connection=True;TrustServerCertificate=True");
        if (store != null)
        {
            services.Replace(ServiceDescriptor.Singleton(store.Factory()));
        }

        return services;
    }

    private static ServiceProvider Build(ServiceCollection services, bool validate = false)
    {
        if (validate)
        {
            // The mediator registers the handlers of every assembly whose code has run in the process; this worker uses Core only.
            var foreign = services
                .Where(x => !x.IsKeyedService)
                .Where(x => x.ServiceType.Namespace == typeof(IMediator).Namespace)
                .Where(x => x.ImplementationType?.Assembly.GetName().Name?.StartsWith("Beacon.", StringComparison.Ordinal) == true)
                .Where(x => x.ImplementationType!.Assembly != typeof(BeaconConfiguration).Assembly)
                .ToList();
            foreach (var registration in foreign)
            {
                services.Remove(registration);
            }
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = validate });
    }

    private static DataSource DataSource(int id, string connection)
    {
        return new DataSource { Id = id, Name = $"source {id}", DataSourceType = DataSourceType.Database, EncryptedConnectionData = connection };
    }

    private static AppSetting Sensitive(int id, string value)
    {
        return new AppSetting { Id = id, Key = "LLM.ApiKey", Category = "LLM", IsSensitive = true, Value = value };
    }

    private sealed class Store
    {
        public List<DataSource> DataSources { get; } = [];

        public List<AppSetting> Settings { get; } = [];

        public List<BeaconUser> Users { get; } = [];

        public List<ChangeApprovalRequest> ChangeRequests { get; } = [];

        public IDbContextFactory<BeaconContext> Factory()
        {
            var saved = new List<object>();
            var sets = new Dictionary<Type, object>
            {
                [typeof(DataSource)] = RecordingBeaconContext.MemorySet(DataSources, saved),
                [typeof(AppSetting)] = RecordingBeaconContext.MemorySet(Settings, saved),
                [typeof(AppSettingHistory)] = RecordingBeaconContext.MemorySet(new List<AppSettingHistory>(), saved),
                [typeof(BeaconUser)] = RecordingBeaconContext.MemorySet(Users, saved),
                [typeof(ChangeApprovalRequest)] = RecordingBeaconContext.MemorySet(ChangeRequests, saved),
                [typeof(QueryApprovalRequest)] = RecordingBeaconContext.MemorySet(new List<QueryApprovalRequest>(), saved)
            };
            var factory = new Mock<IDbContextFactory<BeaconContext>>();
            factory
                .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new RecordingBeaconContext(sets, saved));

            return factory.Object;
        }
    }

    private sealed class JobRunner : IHostedService
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class HostScheduler : IBeaconScheduler
    {
        public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => Task.CompletedTask;

        public Task Remove(int subscriptionId, string subscriptionName) => Task.CompletedTask;
    }

    private sealed class HostPrincipal : IBeaconRequestPrincipal
    {
        public bool HasRequest => false;

        public System.Security.Claims.ClaimsPrincipal? User => null;
    }

    private sealed class NoTransformation : Microsoft.AspNetCore.Authentication.IClaimsTransformation
    {
        public Task<System.Security.Claims.ClaimsPrincipal> TransformAsync(System.Security.Claims.ClaimsPrincipal principal) => Task.FromResult(principal);
    }
}
