using System.Data.Common;
using System.Security.Cryptography;
using Beacon.Api.Authentication;
using Beacon.Core.Data;
using Beacon.Core.Models.UserManagement;
using Beacon.Core.Services;
using Beacon.SampleProject.Warp;
using Beacon.Tests.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal;
using NUnit.Framework;
using Warp.Worker;

namespace Beacon.Tests.Integration.Api;

/// <summary>
/// Spins up Beacon.SampleProject's Program in-process for endpoint integration tests.
/// The host needs a PostgreSQL database: <see cref="TestConnectionStringEnvVar"/> names a throwaway one. The factory
/// brings it into the state the tests assume: Beacon's schema migrated (the sample host does not migrate it itself)
/// and first-run setup completed, so Beacon's routes answer as on a running installation and not with the redirect
/// to the setup page. Without a database the fixtures are inconclusive (<see cref="BootstrapFailed"/>), so a machine
/// without PostgreSQL still gets a green build.
/// </summary>
public sealed class BeaconWebApplicationFactory : WebApplicationFactory<Program>
{
    public const string TestConnectionStringEnvVar = "BEACON_TEST_CONNECTION_STRING";

    /// <summary>Set (to anything) where the host tests must run: a host that cannot start then fails them.</summary>
    public const string RequireHostTestsEnvVar = "BEACON_REQUIRE_HOST_TESTS";

    private const string SetupUserName = "beacon-host-tests";

    // Any fixed number: the advisory lock the test hosts of one database start under.
    private const long StartLockKey = 0x426561636F6E54;

    // UsePostgreSql(connectionString) builds a data source the container does not own, so its pool outlives the host.
    // A fixture run starts several hosts on each target framework: left open, their pools together pass a default
    // server's 100 connections.
    private readonly List<DbDataSource> _hostDataSources = [];

    /// <summary>
    /// Whether a host that cannot start is a failure: a test database is configured, or the run requires the host tests.
    /// </summary>
    public static bool HostIsExpected =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(TestConnectionStringEnvVar))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RequireHostTestsEnvVar));

    /// <summary>
    /// Ends a fixture whose host did not start: inconclusive on a machine without a test database, a failure where one
    /// is configured or required, so a broken fixture cannot pass as a skipped one.
    /// </summary>
    public static void BootstrapFailed(Exception ex)
    {
        var message = $"Beacon host failed to bootstrap: {ex.GetType().Name}: {ex.Message}";
        if (HostIsExpected)
        {
            Assert.Fail(message);
        }

        Assert.Inconclusive($"{message}. Set {TestConnectionStringEnvVar} to a reachable Postgres connection string.");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        // The contract tests read the document anonymously; outside Development it is otherwise gated.
        builder.UseSetting("Beacon:OpenApi:Anonymous", "true");

        // The sample lists /openapi among Beacon's own paths (index 1), where an anonymous request is sent to the login
        // page. Here the document is a plain host route (it is anonymous in this host).
        builder.UseSetting("Beacon:Authentication:AdditionalPaths:1", "/warp");

        // UseSetting (not ConfigureAppConfiguration) — with minimal hosting the app's own
        // appsettings.json loads after factory-added configuration sources and would win;
        // UseSetting values are applied on top of the app's configuration.
        var testConnectionString = Environment.GetEnvironmentVariable(TestConnectionStringEnvVar);
        if (!string.IsNullOrWhiteSpace(testConnectionString))
        {
            builder.UseSetting("ConnectionStrings:BeaconContext", testConnectionString);
        }

        // The sample commits no encryption key, and Testing reads no user secrets: a key made for this run, unless the
        // environment supplies one.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Beacon__EncryptionKey")))
        {
            builder.UseSetting("Beacon:EncryptionKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        }

        // Testing is not Development: Data Protection needs an application name and a key ring encrypted at rest.
        builder.UseSetting(BeaconDataProtectionExtensions.ApplicationNameKey, "beacon-integration-tests");
        builder.ConfigureTestServices(TestDataProtection.UseEncryptedInMemoryKeyRing);
        builder.ConfigureTestServices(StopOnceHostedService.Wrap<WarpServerRegistration<WarpDbContext>>);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // `dotnet test` runs both target frameworks at once, and each starts hosts on the one test database: starting
        // (the Warp migration) and preparing it go one host at a time, under a session lock that ends with the connection.
        using var startLock = TakeStartLock();

        var host = base.CreateHost(builder);
        try
        {
            RememberDataSource(host.Services);
            Core.ServiceConfiguration.UseBeacon(host.Services, createSchema: true);
            CompleteFirstRunSetup(host.Services);
        }
        catch
        {
            host.Dispose();
            throw;
        }

        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }

        lock (_hostDataSources)
        {
            foreach (var dataSource in _hostDataSources)
            {
                dataSource.Dispose();
            }

            _hostDataSources.Clear();
        }
    }

    private void RememberDataSource(IServiceProvider services)
    {
        using var context = services.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
#pragma warning disable EF1001 // the data source Beacon built is reachable only through the provider's options
        var dataSource = context.GetService<IDbContextOptions>().FindExtension<NpgsqlOptionsExtension>()?.DataSource;
#pragma warning restore EF1001
        if (dataSource != null)
        {
            lock (_hostDataSources)
            {
                _hostDataSources.Add(dataSource);
            }
        }
    }

    private static NpgsqlConnection? TakeStartLock()
    {
        var connectionString = Environment.GetEnvironmentVariable(TestConnectionStringEnvVar);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        try
        {
            connection.Open();
            using var command = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", connection) { CommandTimeout = 300 };
            command.Parameters.AddWithValue("key", StartLockKey);
            command.ExecuteNonQuery();

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    // A database without a super admin answers Beacon's routes with the redirect to the setup page. The account is made
    // only then, with a password made for this call and kept nowhere: nothing signs in as it.
    private static void CompleteFirstRunSetup(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserManagementService>();

        if (!users.IsFirstRunAsync().GetAwaiter().GetResult())
        {
            return;
        }

        var password = $"{Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))}aA1!";
        users.CreateSuperAdminAsync(
            new CreateSuperAdminRequest
            {
                UserName = SetupUserName,
                Password = password,
                ConfirmPassword = password
            })
            .GetAwaiter()
            .GetResult();
    }
}
