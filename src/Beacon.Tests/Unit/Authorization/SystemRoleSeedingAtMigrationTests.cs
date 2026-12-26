using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;
using NUnit.Framework;
using Beacon.Core;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.PostgreSql;
using Beacon.Core.Services;
using Beacon.Core.SqlServer;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.Authorization;

/// <summary>
/// <c>UseBeacon</c> adds the missing system roles after it applied the migrations, under the configured names, and a
/// migration run with an invalid role mapping stops before it touches the database. Against real servers:
/// <c>SystemRoleSeedingIntegrationTests</c>.
/// </summary>
[TestFixture]
public class SystemRoleSeedingAtMigrationTests
{
    private static readonly RoleMappingOptions TwoPermissionsOnOneRole = new()
    {
        Roles = new FunctionalRoleNames { Approver = "Reviewer", Auditor = "Reviewer" }
    };

    [Test]
    public void UseBeacon_AddsEverySystemRole_AfterTheMigrations()
    {
        var store = new Store();

        store.UseBeacon(new RoleMappingOptions { Roles = new FunctionalRoleNames { Auditor = "Compliance Reviewer" } });

        store.Steps.First().Should().Be("migrate");
        store.Steps.Skip(1).Should().BeEquivalentTo(
            "Admin", "Editor", "Viewer", "Approver", "Compliance Reviewer", "SecurityAdmin", "UserAdmin", "DataSourceAdmin", "MigrationOperator");
        store.Roles.Should().OnlyContain(x => x.IsSystemRole);
        store.Roles.Where(x => x.Level != RoleService.RoleLevels.Functional).Select(x => (x.Name, x.Level)).Should().BeEquivalentTo(
            [("Admin", RoleService.RoleLevels.Admin), ("Editor", RoleService.RoleLevels.Editor), ("Viewer", RoleService.RoleLevels.Viewer)]);
    }

    [Test]
    public void UseBeacon_Again_WritesNothing()
    {
        var store = new Store();
        store.UseBeacon(new RoleMappingOptions());
        store.Steps.Clear();

        store.UseBeacon(new RoleMappingOptions());

        store.Steps.Should().Equal("migrate");
        store.Logs.Entries.Should().BeEmpty();
    }

    [Test]
    public void UseBeacon_ARoleAnotherInstanceAddsFirst_IsNoError_AndTheOthersAreAdded()
    {
        var store = new Store { AddedElsewhere = "Editor" };

        store.UseBeacon(new RoleMappingOptions());

        store.Roles.Select(x => x.Name).Should().OnlyHaveUniqueItems().And.HaveCount(9);
        store.Logs.Entries.Should().BeEmpty();
    }

    [Test]
    public void UseBeacon_ARoleRefusedAndStillMissing_IsLogged_AndTheOthersAreAdded()
    {
        var store = new Store { Refused = "UserAdmin" };

        store.UseBeacon(new RoleMappingOptions());

        store.Roles.Should().HaveCount(8);
        var warning = store.Logs.Entries.Should().ContainSingle().Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Message.Should().Be("The UserAdmin role could not be added and is still missing");
    }

    [Test]
    public void UseBeacon_RefusesAnInvalidRoleMapping_BeforeMigrating()
    {
        var store = new Store();

        var act = () => store.UseBeacon(TwoPermissionsOnOneRole);

        act.Should().Throw<OptionsValidationException>().WithMessage("*Auditor names the same role as Approver*");
        store.Steps.Should().BeEmpty();
    }

    [Test]
    public async Task TheStandaloneMigrators_RefuseAnInvalidRoleMapping_BeforeConnecting()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Port=1;Database=unused");
        var sqlServer = new SqlConnectionStringBuilder { DataSource = "localhost,1", InitialCatalog = "unused" }.ConnectionString;
        var actions = new Func<Task>[]
        {
            () => BeaconPostgreSqlMigrator.MigrateAsync(dataSource, TwoPermissionsOnOneRole),
            () => BeaconPostgreSqlMigrator.MigrateAsync("Host=localhost;Port=1;Database=unused", TwoPermissionsOnOneRole),
            () => BeaconSqlServerMigrator.MigrateAsync(sqlServer, TwoPermissionsOnOneRole)
        };

        foreach (var act in actions)
        {
            await act.Should().ThrowAsync<OptionsValidationException>().WithMessage("*Auditor names the same role as Approver*");
        }
    }

    // Beacon's store as UseBeacon sees it: applying the migrations is noted instead of run, and the roles table is a list
    // with a unique name.
    private sealed class Store
    {
        public List<string> Steps { get; } = [];

        public List<BeaconRole> Roles { get; } = [];

        public LogRecorder Logs { get; } = new();

        /// <summary>A role another instance adds between this one's read and its insert.</summary>
        public string? AddedElsewhere { get; init; }

        /// <summary>A role whose insert is refused though no role of that name can be read.</summary>
        public string? Refused { get; init; }

        public void UseBeacon(RoleMappingOptions mapping)
        {
            var contexts = new Mock<IDbContextFactory<BeaconContext>>();
            contexts
                .Setup(x => x.CreateDbContext())
                .Returns(() => new StoreContext(this));

            var services = new ServiceCollection();
            services.AddLogging(x => x.AddProvider(Logs));
            services.AddSingleton(contexts.Object);
            services.AddSingleton<IValidateOptions<RoleMappingOptions>, RoleMappingOptionsValidator>();
            services.AddOptions<RoleMappingOptions>().Configure(x => x.Roles = mapping.Roles);
            using var provider = services.BuildServiceProvider();

            ServiceConfiguration.UseBeacon(provider);
        }

        public void Insert(BeaconRole role)
        {
            if (role.Name == AddedElsewhere)
            {
                Roles.Add(new BeaconRole { Name = role.Name, Level = role.Level, IsSystemRole = role.IsSystemRole });
            }

            if (role.Name == Refused || Roles.Any(x => x.Name == role.Name))
            {
                throw new DbUpdateException("duplicate", new PostgresException("duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation));
            }

            Roles.Add(role);
            Steps.Add(role.Name);
        }
    }

    private sealed class StoreContext(Store store) : BeaconContext(Options, "beacon")
    {
        private static readonly DbContextOptions<StoreContext> Options =
            new DbContextOptionsBuilder<StoreContext>()
                .UseNpgsql("Host=localhost;Port=1;Database=unused")
                .UseSnakeCaseNamingConvention()
                .ReplaceService<IMigrator, NotingMigrator>()
                .Options;

        private readonly List<object> _added = [];

        public Store Store => store;

        public override DbSet<TEntity> Set<TEntity>()
        {
            return typeof(TEntity) == typeof(BeaconRole)
                ? (DbSet<TEntity>)(object)RecordingBeaconContext.MemorySet(store.Roles, _added)
                : base.Set<TEntity>();
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            foreach (var role in _added.OfType<BeaconRole>())
            {
                store.Insert(role);
            }

            return _added.Count;
        }
    }

    private sealed class NotingMigrator(ICurrentDbContext current) : IMigrator
    {
        public void Migrate(string? targetMigration = null) => ((StoreContext)current.Context).Store.Steps.Add("migrate");

        public Task MigrateAsync(string? targetMigration = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public string GenerateScript(
            string? fromMigration = null,
            string? toMigration = null,
            MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default) => throw new NotSupportedException();

        public bool HasPendingModelChanges() => false;
    }
}
