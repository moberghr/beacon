using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;
using Beacon.Core;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.PostgreSql;
using Beacon.Core.SqlServer;
using Beacon.Core.Worker;

namespace Beacon.Tests.Integration;

/// <summary>
/// The system roles exist once a real database is migrated, through <c>UseBeacon</c> and through the standalone migrator:
/// each role once, also when migrated again and when several processes seed at the same time. Each fixture creates and
/// drops a database of its own; without its environment variable it is inconclusive.
/// </summary>
public abstract class SystemRoleSeedingIntegrationTests
{
    private const int Instances = 8;

    private static readonly string[] EverySystemRole =
        ["Admin:3", "Editor:2", "Viewer:1", "Approver:0", "Auditor:0", "SecurityAdmin:0", "UserAdmin:0", "DataSourceAdmin:0", "MigrationOperator:0"];

    private string? _adminConnectionString;

    protected abstract string ConnectionStringEnvVar { get; }

    protected string Database { get; private set; } = null!;

    [SetUp]
    public async Task SetUp()
    {
        _adminConnectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvVar);
        if (string.IsNullOrWhiteSpace(_adminConnectionString))
        {
            Assert.Inconclusive($"{ConnectionStringEnvVar} is not set.");
        }

        Database = $"beacon_roles_{Guid.NewGuid():N}";
        await CreateDatabaseAsync(_adminConnectionString!);
    }

    [TearDown]
    public async Task TearDown()
    {
        if (!string.IsNullOrWhiteSpace(_adminConnectionString))
        {
            await DropDatabaseAsync(_adminConnectionString);
        }
    }

    [Test]
    public async Task UseBeacon_SeedsEverySystemRole_Once()
    {
        await using var provider = BuildProvider();

        ServiceConfiguration.UseBeacon(provider, createSchema: true);
        ServiceConfiguration.UseBeacon(provider, createSchema: true);

        (await RolesAsync(provider)).Should().BeEquivalentTo(EverySystemRole);
    }

    [Test]
    public async Task TheStandaloneMigrator_SeedsEverySystemRole_Once()
    {
        await MigrateAsync(null);
        await MigrateAsync(null);

        await using var provider = BuildProvider();
        (await RolesAsync(provider)).Should().BeEquivalentTo(EverySystemRole);
    }

    [Test]
    public async Task TheStandaloneMigrator_WithTheHostsRoleNames_SeedsWhatUseBeaconWould()
    {
        await MigrateAsync(new RoleMappingOptions { Roles = new FunctionalRoleNames { Auditor = "Compliance Reviewer" } });

        await using var provider = BuildProvider(("Beacon:Authorization:Roles:Auditor", "Compliance Reviewer"));
        ServiceConfiguration.UseBeacon(provider);

        (await RolesAsync(provider)).Should().BeEquivalentTo(EverySystemRole.Select(x => x == "Auditor:0" ? "Compliance Reviewer:0" : x));
    }

    [Test]
    public async Task InstancesSeedingAtTheSameTime_AddEachRoleOnce_AndNoneFails()
    {
        await using var provider = BuildProvider();
        ServiceConfiguration.UseBeacon(provider, createSchema: true);

        for (var round = 0; round < 5; round++)
        {
            await using (var context = await ContextAsync(provider))
            {
                await context.Roles.ExecuteDeleteAsync();
            }

            using var start = new Barrier(Instances);
            var instances = Enumerable.Range(0, Instances)
                .Select(x => Task.Factory.StartNew(() => MigrateTogether(x, start, provider), TaskCreationOptions.LongRunning))
                .ToList();
            await Task.WhenAll(instances);

            (await RolesAsync(provider)).Should().BeEquivalentTo(EverySystemRole);
        }
    }

    protected abstract Task CreateDatabaseAsync(string adminConnectionString);

    protected abstract Task DropDatabaseAsync(string adminConnectionString);

    protected abstract Task MigrateAsync(RoleMappingOptions? roleMapping);

    protected abstract void UseStore(BeaconBuilder builder);

    // On its own thread: half the instances are hosts, half migrator processes.
    private void MigrateTogether(int instance, Barrier start, IServiceProvider provider)
    {
        start.SignalAndWait();
        if (instance % 2 == 0)
        {
            ServiceConfiguration.UseBeacon(provider);
            return;
        }

        MigrateAsync(null).GetAwaiter().GetResult();
    }

    private static Task<BeaconContext> ContextAsync(IServiceProvider provider)
    {
        return provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContextAsync();
    }

    private static async Task<List<string>> RolesAsync(IServiceProvider provider)
    {
        await using var context = await ContextAsync(provider);
        var roles = await context.Roles
            .Where(x => x.IsSystemRole)
            .Select(x => new { x.Name, x.Level })
            .ToListAsync();

        return roles
            .Select(x => $"{x.Name}:{x.Level}")
            .ToList();
    }

    // User management stays off, as on a host that only migrates: the roles are seeded all the same.
    private ServiceProvider BuildProvider(params (string Key, string Value)[] settings)
    {
        var values = settings.ToDictionary(x => x.Key, x => (string?)x.Value);
        values["Beacon:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
        var services = new ServiceCollection();
        UseStore(services.AddBeaconServices(configuration, x => x.AddBeaconScheduler<NoOpScheduler>()));

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private sealed class NoOpScheduler : IBeaconScheduler
    {
        public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => Task.CompletedTask;

        public Task Remove(int subscriptionId, string subscriptionName) => Task.CompletedTask;
    }
}

/// <summary>On PostgreSQL with pgvector; needs the superuser connection string of <see cref="PostgreSqlHostDataSourceMigrationTests"/>.</summary>
[TestFixture]
public sealed class PostgreSqlSystemRoleSeedingTests : SystemRoleSeedingIntegrationTests
{
    private string _connectionString = null!;

    protected override string ConnectionStringEnvVar => PostgreSqlHostDataSourceMigrationTests.AdminConnectionStringEnvVar;

    protected override async Task CreateDatabaseAsync(string adminConnectionString)
    {
        await ExecuteAsync(adminConnectionString, $"CREATE DATABASE \"{Database}\"");
        _connectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = Database }.ConnectionString;
    }

    protected override Task DropDatabaseAsync(string adminConnectionString)
    {
        return ExecuteAsync(adminConnectionString, $"DROP DATABASE IF EXISTS \"{Database}\" WITH (FORCE)");
    }

    protected override Task MigrateAsync(RoleMappingOptions? roleMapping)
    {
        return roleMapping == null
            ? BeaconPostgreSqlMigrator.MigrateAsync(_connectionString)
            : BeaconPostgreSqlMigrator.MigrateAsync(_connectionString, roleMapping);
    }

    protected override void UseStore(BeaconBuilder builder) => builder.UsePostgreSql(_connectionString);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// On SQL Server; needs the connection string of <see cref="SqlServerMigrationWriterIntegrationTests"/>, here for a login
/// that may create a database.
/// </summary>
[TestFixture]
public sealed class SqlServerSystemRoleSeedingTests : SystemRoleSeedingIntegrationTests
{
    private string _connectionString = null!;

    protected override string ConnectionStringEnvVar => SqlServerMigrationWriterIntegrationTests.ConnectionStringEnvVar;

    protected override async Task CreateDatabaseAsync(string adminConnectionString)
    {
        await ExecuteAsync(adminConnectionString, $"CREATE DATABASE [{Database}]");
        _connectionString = new SqlConnectionStringBuilder(adminConnectionString) { InitialCatalog = Database }.ConnectionString;
    }

    protected override Task DropDatabaseAsync(string adminConnectionString)
    {
        return ExecuteAsync(
            adminConnectionString,
            $"IF DB_ID(N'{Database}') IS NOT NULL BEGIN ALTER DATABASE [{Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Database}]; END");
    }

    protected override Task MigrateAsync(RoleMappingOptions? roleMapping)
    {
        return roleMapping == null
            ? BeaconSqlServerMigrator.MigrateAsync(_connectionString)
            : BeaconSqlServerMigrator.MigrateAsync(_connectionString, roleMapping);
    }

    protected override void UseStore(BeaconBuilder builder) => builder.UseSqlServer(_connectionString);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
