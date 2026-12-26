using System.Security.Claims;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using NUnit.Framework;
using Beacon.Core;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Models;
using Beacon.Core.PostgreSql;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Core.Worker;

namespace Beacon.Tests.Integration;

/// <summary>
/// The host user resolver over Beacon's own services on a real PostgreSQL server: the rows, events and stamps one
/// transaction writes, and two replicas that meet the same person at the same time. Needs
/// <see cref="PostgreSqlHostDataSourceMigrationTests.AdminConnectionStringEnvVar"/> (a database of its own is created and
/// dropped); inconclusive without it.
/// </summary>
[TestFixture]
public class HostUserResolverPostgresTests
{
    private string? _adminConnectionString;
    private string _database = null!;
    private NpgsqlDataSource? _dataSource;
    private ServiceProvider? _provider;
    private IDbContextFactory<BeaconContext> _contexts = null!;
    private readonly HostDirectory _directory = new();

    [SetUp]
    public async Task SetUp()
    {
        _directory.Answer = null;
        _adminConnectionString = Environment.GetEnvironmentVariable(PostgreSqlHostDataSourceMigrationTests.AdminConnectionStringEnvVar);
        if (string.IsNullOrWhiteSpace(_adminConnectionString))
        {
            Assert.Inconclusive($"{PostgreSqlHostDataSourceMigrationTests.AdminConnectionStringEnvVar} is not set.");
        }

        _database = $"beacon_host_users_{Guid.NewGuid():N}";
        await ExecuteAsAdminAsync($"CREATE DATABASE \"{_database}\"");
        _dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = _database }.ConnectionString);
        _provider = BuildProvider();
        ServiceConfiguration.UseBeacon(_provider, createSchema: true);
        _contexts = _provider.GetRequiredService<IDbContextFactory<BeaconContext>>();
    }

    [TearDown]
    public async Task TearDown()
    {
        if (string.IsNullOrWhiteSpace(_adminConnectionString))
        {
            return;
        }

        if (_provider != null)
        {
            await _provider.DisposeAsync();
        }

        if (_dataSource != null)
        {
            await _dataSource.DisposeAsync();
        }

        await ExecuteAsAdminAsync($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Test]
    public async Task APerson_IsCreated_Changed_Disabled_AndEnabledAgain()
    {
        _directory.Answer = Person("Viewer");
        (await ResolveAsync()).RoleNames.Should().Equal("Viewer");
        var created = await UserAsync();
        created.UserRoles.Should().ContainSingle().Which.Source.Should().Be(RoleGrantSource.Host);

        _directory.Answer = Person("Editor") with { UserName = "ada.l" };
        (await ResolveAsync()).RoleNames.Should().Equal("Editor");
        var changed = await UserAsync();
        changed.UserName.Should().Be("ada.l");
        changed.UserRoles.Should().ContainSingle().Which.Role.Name.Should().Be("Editor");
        changed.SecurityStamp.Should().NotBe(created.SecurityStamp);

        var stable = changed.SecurityStamp;
        await ResolveAsync();
        (await UserAsync()).SecurityStamp.Should().Be(stable, "nothing changed");

        await AddKeyAsync(changed.Id);
        _directory.Answer = null;
        (await ResolveAsync()).IsAllowed.Should().BeFalse();
        var disabled = await UserAsync();
        disabled.IsEnabled.Should().BeFalse();
        disabled.HostDisabledTime.Should().NotBeNull();
        await using (var context = await _contexts.CreateDbContextAsync())
        {
            (await context.ApiKeyCredentials.Where(x => !x.IsRevoked).CountAsync()).Should().Be(0);
        }

        _directory.Answer = Person("Editor") with { UserName = "ada.l" };
        (await ResolveAsync()).IsAllowed.Should().BeTrue();
        (await UserAsync()).Should().Match<BeaconUser>(x => x.IsEnabled && x.HostDisabledTime == null);

        (await EventsAsync()).Should().Equal(
            SecurityAuditActions.UserProvisioned,
            SecurityAuditActions.UserUpdated,
            SecurityAuditActions.RolesChanged,
            SecurityAuditActions.UserDisabled,
            SecurityAuditActions.UserEnabled);
    }

    [Test]
    public async Task ReplicasThatMeetAPersonAtTheSameTime_CreateThemOnce_AndChangeThemOnce()
    {
        var replicas = Enumerable.Range(0, 8).Select(_ => BuildProvider()).ToList();
        try
        {
            _directory.Answer = Person("Viewer");
            await Task.WhenAll(replicas.Select(ResolveAsync));
            _directory.Answer = Person("Editor");
            var sessions = await Task.WhenAll(replicas.Select(ResolveAsync));

            sessions.Should().OnlyContain(x => x.IsAllowed && x.RoleNames.Single() == "Editor");
            (await UserAsync()).UserRoles.Should().ContainSingle();
            (await EventsAsync()).Should().Equal(SecurityAuditActions.UserProvisioned, SecurityAuditActions.RolesChanged);
        }
        finally
        {
            foreach (var replica in replicas)
            {
                await replica.DisposeAsync();
            }
        }
    }

    [Test]
    public async Task AnArchivedPerson_IsRefused_AndNotCreatedAgain()
    {
        _directory.Answer = Person("Viewer");
        await ResolveAsync();
        await using (var context = await _contexts.CreateDbContextAsync())
        {
            (await context.Users.SingleAsync()).Archive();
            await context.SaveChangesAsync();
        }

        (await ResolveAsync()).Refusal.Should().Be(HostUserRefusals.Archived);

        await using var after = await _contexts.CreateDbContextAsync();
        (await after.Users.IgnoreQueryFilters().CountAsync()).Should().Be(1);
    }

    [Test]
    public async Task AnMcpUserOfAnIdentityProvider_AndTheHostsUser_AreNeverMerged_WhicheverComesFirst()
    {
        const string issuer = "https://id.example.test/realms/main";
        await using var scope = _provider!.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserManagementService>();
        _directory.Answer = Person("Editor");

        await users.GetOrCreateExternalUserAsync("ext-ada", issuer, "ada.mcp", null, null, "Viewer");
        (await ResolveAsync()).Refusal.Should().Be(HostUserRefusals.OtherIdentityProvider);
        (await UserAsync()).UserRoles.Should().ContainSingle().Which.Role.Name.Should().Be("Viewer");

        await using (var context = await _contexts.CreateDbContextAsync())
        {
            await context.UserRoles.ExecuteDeleteAsync();
            await context.Users.ExecuteDeleteAsync();
        }

        (await ResolveAsync()).RoleNames.Should().Equal("Editor");
        var sameId = () => users.GetOrCreateExternalUserAsync("ext-ada", issuer, "ada.mcp", null, null, "Viewer");
        var sameUserName = () => users.GetOrCreateExternalUserAsync("subject-1", issuer, "ada", null, null, "Viewer");
        await sameId.Should().ThrowAsync<BeaconException>();
        await sameUserName.Should().ThrowAsync<BeaconException>();
        (await UserAsync()).UserRoles.Should().ContainSingle().Which.Role.Name.Should().Be("Editor");
    }

    private static BeaconHostUser Person(params string[] roles) => new("ext-ada", "ada", "ada@example.test", null, roles);

    private Task<HostUserSession> ResolveAsync() => ResolveAsync(_provider!);

    private static Task<HostUserSession> ResolveAsync(ServiceProvider provider)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "ext-ada")], "HostSession"));

        return provider.GetRequiredService<HostUserSessions>().GetAsync(principal, CancellationToken.None);
    }

    private async Task<BeaconUser> UserAsync()
    {
        await using var context = await _contexts.CreateDbContextAsync();

        return await context.Users
            .Include(x => x.UserRoles)
            .ThenInclude(x => x.Role)
            .SingleAsync();
    }

    private async Task<List<string>> EventsAsync()
    {
        await using var context = await _contexts.CreateDbContextAsync();

        return await context.SecurityAuditEvents
            .Where(x => x.Action.StartsWith("identity."))
            .OrderBy(x => x.Id)
            .Select(x => x.Action)
            .ToListAsync();
    }

    private async Task AddKeyAsync(int userId)
    {
        await using var context = await _contexts.CreateDbContextAsync();
        context.ApiKeyCredentials.Add(new ApiKeyCredential { UserId = userId, Name = "key", KeyHash = "hash", KeyPrefix = "prefix" });
        await context.SaveChangesAsync();
    }

    private async Task ExecuteAsAdminAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand(sql, admin);
        await command.ExecuteNonQueryAsync();
    }

    // Beacon's own services with the resolver, asked on every request; each provider is one replica.
    private ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_dataSource!);
        services.AddSingleton(_directory);
        services.AddSingleton(new Mock<IBeaconUserContext>().Object);

        // A key made for this run: AddBeaconServices refuses to start without a random one (§1.1).
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Beacon:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            })
            .Build();
        services.AddBeaconServices(
                configuration,
                x =>
                {
                    x.AddBeaconScheduler<NoOpScheduler>();
                    x.UserManagement.Enabled = true;
                    x.UserManagement.HostOwnsSignIn = true;
                })
            .AddHostUserResolver<DirectoryResolver>(x => x.CacheDuration = TimeSpan.Zero)
            .UsePostgreSql(x => x.GetRequiredService<NpgsqlDataSource>());

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private sealed class HostDirectory
    {
        public BeaconHostUser? Answer { get; set; }
    }

    private sealed class DirectoryResolver(HostDirectory directory) : IBeaconHostUserResolver
    {
        public Task<BeaconHostUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
        {
            return Task.FromResult(directory.Answer);
        }
    }

    private sealed class NoOpScheduler : IBeaconScheduler
    {
        public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => Task.CompletedTask;

        public Task Remove(int subscriptionId, string subscriptionName) => Task.CompletedTask;
    }
}
