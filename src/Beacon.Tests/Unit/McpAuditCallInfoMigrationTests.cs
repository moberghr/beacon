using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Beacon.Core;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.PostgreSql;
using Beacon.Core.SqlServer;
using Beacon.Core.Worker;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// The migration behind the MCP audit row's call info, checked offline on both providers (nothing connects, nothing is
/// migrated): it adds five nullable columns to the MCP audit table (a system caller's name, the client's name and version,
/// and a host endpoint's status code and response size), without defaults, foreign keys or indexes. It runs no SQL and
/// backfills nothing: rows from before it keep their first-version seal, which does not cover the new columns. Up is exactly
/// the difference between the model before it and its target model, Down is exactly the way back, its target model
/// differs from the next migration's (<c>AddKnowledgeSources</c>) only by that migration, which sorts right after it, and
/// the model has no pending changes.
/// </summary>
[TestFixture]
public class McpAuditCallInfoMigrationTests
{
    private const string Suffix = "_AddMcpAuditCallInfo";

    [TestCase(false, "integer")]
    [TestCase(true, "int")]
    public void TheMigration_AddsTheCallInfoColumns_AndIsTheSnapshotBeforeTheNextOne(bool sqlServer, string intType)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();
        var audit = Named(sqlServer, "mcp_audit_logs");

        var migration = MigrationNamed(context, migrations, Suffix);
        var previous = MigrationNamed(context, migrations, "_AddDescriptionItems");
        var before = Initialized(previous.TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        migration.UpOperations.Should().NotContain(x => x is SqlOperation, "nothing rewrites or backfills a stored (sealed) row");
        migration.DownOperations.Should().NotContain(x => x is SqlOperation);
        migration.UpOperations.Should().AllBeOfType<AddColumnOperation>("five columns, no index, key or table");
        migration.UpOperations.OfType<AddColumnOperation>()
            .Select(x => $"{x.Schema}.{x.Table}.{x.Name} {x.ColumnType} {x.IsNullable} {x.DefaultValue ?? "none"}")
            .Should().BeEquivalentTo(
                [
                    $"beacon.{audit}.{Named(sqlServer, "caller_name")} {Text(sqlServer, 200)} True none",
                    $"beacon.{audit}.{Named(sqlServer, "client_name")} {Text(sqlServer, 100)} True none",
                    $"beacon.{audit}.{Named(sqlServer, "client_version")} {Text(sqlServer, 50)} True none",
                    $"beacon.{audit}.{Named(sqlServer, "http_status_code")} {intType} True none",
                    $"beacon.{audit}.{Named(sqlServer, "response_bytes")} {intType} True none"
                ],
                "every existing row has no call info, and none is made up for it");

        Signatures(migration.UpOperations)
            .Should().BeEquivalentTo(Signatures(differ.GetDifferences(before, target)), "Up is exactly the difference from the model before");
        Signatures(migration.DownOperations)
            .Should().BeEquivalentTo(Signatures(differ.GetDifferences(target, before)), "Down removes exactly what Up adds");
        var next = MigrationNamed(context, migrations, "_AddKnowledgeSources");
        Signatures(differ.GetDifferences(target, Initialized(next.TargetModel!, initializer).GetRelationalModel()))
            .Should().BeEquivalentTo(
                Signatures(next.UpOperations),
                "this migration's target model differs from the next one's only by the next migration");
        context.Database.HasPendingModelChanges().Should().BeFalse("the snapshot matches the model");
        migrations.Migrations.Keys
            .Order(StringComparer.Ordinal)
            .SkipWhile(x => !x.EndsWith(Suffix, StringComparison.Ordinal))
            .Skip(1)
            .First()
            .Should().EndWith("_AddKnowledgeSources", "the next migration sorts right after it");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheModel_BoundsTheCallInfoTexts_AndKeepsEveryCallInfoColumnOptional(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var audit = context.Model.FindEntityType(typeof(McpAuditLog))!;

        audit.FindProperty(nameof(McpAuditLog.CallerName))!.GetMaxLength().Should().Be(200);
        audit.FindProperty(nameof(McpAuditLog.ClientName))!.GetMaxLength().Should().Be(100);
        audit.FindProperty(nameof(McpAuditLog.ClientVersion))!.GetMaxLength().Should().Be(50);
        new[]
            {
                nameof(McpAuditLog.CallerName),
                nameof(McpAuditLog.ClientName),
                nameof(McpAuditLog.ClientVersion),
                nameof(McpAuditLog.HttpStatusCode),
                nameof(McpAuditLog.ResponseBytes)
            }
            .Select(x => audit.FindProperty(x)!)
            .Should().OnlyContain(x => x.IsNullable, "a call without call info (every tool but a host endpoint's, a user caller) stores null");
    }

    // PostgreSQL names tables and columns in snake_case; SQL Server keeps the model's PascalCase.
    private static string Named(bool sqlServer, string name)
    {
        return sqlServer
            ? string.Concat(name.Split('_').Select(x => char.ToUpperInvariant(x[0]) + x[1..]))
            : name;
    }

    // A string column of the given length (null: unbounded) as each provider types it.
    private static string Text(bool sqlServer, int? length)
    {
        return (sqlServer, length) switch
        {
            (true, null) => "nvarchar(max)",
            (true, { } x) => $"nvarchar({x})",
            (false, null) => "text",
            (false, { } x) => $"character varying({x})"
        };
    }

    // What an operation changes, in a form two operation lists can be compared by: names, tables, columns with their type,
    // length, default and value generation, foreign keys with their delete rule, and indexes with their uniqueness and filter.
    private static List<string> Signatures(IEnumerable<MigrationOperation> operations)
    {
        var signatures = new List<string>();
        foreach (var operation in operations)
        {
            switch (operation)
            {
                case CreateTableOperation table:
                    signatures.Add($"create {table.Schema}.{table.Name} pk {table.PrimaryKey?.Name}");
                    signatures.AddRange(table.Columns.Select(x => $"column {table.Name}.{x.Name} {Signature(x)}"));
                    signatures.AddRange(table.ForeignKeys.Select(Signature));
                    signatures.AddRange(table.UniqueConstraints.Select(x => $"unique {x.Name} {table.Name}({string.Join(",", x.Columns)})"));
                    break;
                case AddColumnOperation column:
                    signatures.Add($"add {column.Schema}.{column.Table}.{column.Name} {Signature(column)}");
                    break;
                case AddForeignKeyOperation foreignKey:
                    signatures.Add(Signature(foreignKey));
                    break;
                case CreateIndexOperation index:
                    signatures.Add($"index {index.Name} {index.Schema}.{index.Table}({string.Join(",", index.Columns)}) {index.IsUnique} {index.Filter}");
                    break;
                case DropTableOperation table:
                    signatures.Add($"drop {table.Schema}.{table.Name}");
                    break;
                case DropColumnOperation column:
                    signatures.Add($"drop {column.Schema}.{column.Table}.{column.Name}");
                    break;
                case DropIndexOperation index:
                    signatures.Add($"drop index {index.Name} {index.Schema}.{index.Table}");
                    break;
                case DropForeignKeyOperation foreignKey:
                    signatures.Add($"drop fk {foreignKey.Name} {foreignKey.Schema}.{foreignKey.Table}");
                    break;
                default:
                    signatures.Add(operation.GetType().Name);
                    break;
            }
        }

        return signatures;
    }

    // Type, length, unicode, nullability, default, and the identity or value generation the provider records.
    private static string Signature(ColumnOperation column)
    {
        var generation = column.GetAnnotations()
            .Where(x => x.Name.Contains("ValueGeneration") || x.Name.Contains("Identity"))
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => $"{x.Name}={x.Value}");

        return $"{column.ColumnType} len={column.MaxLength} unicode={column.IsUnicode} fixed={column.IsFixedLength} "
            + $"precision={column.Precision}/{column.Scale} null={column.IsNullable} default={column.DefaultValue} "
            + $"defaultSql={column.DefaultValueSql} computed={column.ComputedColumnSql} [{string.Join(";", generation)}]";
    }

    private static string Signature(AddForeignKeyOperation foreignKey)
    {
        return $"fk {foreignKey.Name} {foreignKey.Schema}.{foreignKey.Table}({string.Join(",", foreignKey.Columns)}) -> "
            + $"{foreignKey.PrincipalSchema}.{foreignKey.PrincipalTable}({string.Join(",", foreignKey.PrincipalColumns!)}) {foreignKey.OnDelete}";
    }

    private static Migration MigrationNamed(BeaconContext context, IMigrationsAssembly migrations, string suffix)
    {
        var id = migrations.Migrations.Keys.Single(x => x.EndsWith(suffix, StringComparison.Ordinal));

        return migrations.CreateMigration(migrations.Migrations[id], context.Database.ProviderName!);
    }

    // A model built by a migration or a snapshot, made ready for the differ as the migrator makes it.
    private static IModel Initialized(IModel model, IModelRuntimeInitializer initializer)
    {
        var finalized = model is IMutableModel mutable ? mutable.FinalizeModel() : model;

        return initializer.Initialize(finalized, designTime: true, validationLogger: null);
    }

    private static ServiceProvider BuildProvider(bool sqlServer)
    {
        var services = new ServiceCollection();
        // A throwaway key: AddBeaconServices refuses to start without one (§1.1). Never a real secret (§1.2).
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Beacon:EncryptionKey"] = TestEncryptionKey.Value })
            .Build();
        var builder = services.AddBeaconServices(configuration, x => x.AddBeaconScheduler<NoOpScheduler>());
        if (sqlServer)
        {
            builder.UseSqlServer("Server=localhost;Database=unused;Trusted_Connection=True;TrustServerCertificate=True");
        }
        else
        {
            builder.UsePostgreSql("Host=localhost;Database=unused;Username=unused;Password=unused");
        }

        return services.BuildServiceProvider();
    }

    private sealed class NoOpScheduler : IBeaconScheduler
    {
        public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => Task.CompletedTask;

        public Task Remove(int subscriptionId, string subscriptionName) => Task.CompletedTask;
    }
}
