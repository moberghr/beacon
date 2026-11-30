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
using Beacon.Core.Data.Entities.Metadata;
using Beacon.Core.Data.Enums;
using Beacon.Core.PostgreSql;
using Beacon.Core.SqlServer;
using Beacon.Core.Worker;
using Beacon.Tests.Common;
using McpSettingsEntity = Beacon.Core.Data.Entities.McpSettings;

namespace Beacon.Tests.Unit;

/// <summary>
/// The migration behind knowledge documentation, checked offline on both providers (nothing connects, nothing is migrated):
/// it creates the description items table (names sized as the catalog's, ids, a structure hash, a model name and times, no
/// foreign key, unique on data source, schema, table and column), adds the documentation-chunk setting that ships off (false
/// on the global row, inherit on a project's row), a project's own instruction (null: inherit the global one, as long as
/// the global one) and the patch's generating model (null: no existing patch was generated). It runs no SQL and backfills
/// nothing. Up is exactly the difference between the model before it and its target model, and Down is exactly the way
/// back. Its target model differs from the next migration's (<c>AddMcpAuditCallInfo</c>) only by that migration, which sorts
/// right after it.
/// </summary>
[TestFixture]
public class DescriptionItemsMigrationTests
{
    private const string Suffix = "_AddDescriptionItems";

    [TestCase(false, "integer", "boolean", "timestamp with time zone")]
    [TestCase(true, "int", "bit", "datetime2")]
    public void TheMigration_CreatesTheDescriptionItemsTable_AndAddsTheNewColumns(
        bool sqlServer, string intType, string boolType, string timeType)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();
        var items = Named(sqlServer, "mcp_description_items");

        var migration = MigrationNamed(context, migrations, Suffix);
        var previous = MigrationNamed(context, migrations, "_AddKnowledgeItemStats");
        var before = Initialized(previous.TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        migration.UpOperations.Should().NotContain(x => x is SqlOperation, "nothing rewrites or backfills a stored row");
        migration.DownOperations.Should().NotContain(x => x is SqlOperation);
        var table = migration.UpOperations.OfType<CreateTableOperation>().Should().ContainSingle().Subject;
        $"{table.Schema}.{table.Name}".Should().Be($"beacon.{items}");
        table.Columns.Select(x => $"{x.Name} {x.ColumnType} {x.IsNullable}")
            .Should().BeEquivalentTo(
                [
                    $"{Named(sqlServer, "id")} {intType} False",
                    $"{Named(sqlServer, "data_source_id")} {intType} False",
                    $"{Named(sqlServer, "schema_name")} {Text(sqlServer, 100)} False",
                    $"{Named(sqlServer, "table_name")} {Text(sqlServer, 200)} False",
                    $"{Named(sqlServer, "column_name")} {Text(sqlServer, 200)} False",
                    $"{Named(sqlServer, "source")} {intType} False",
                    $"{Named(sqlServer, "written_at")} {timeType} False",
                    $"{Named(sqlServer, "written_by_user_id")} {intType} True",
                    $"{Named(sqlServer, "generated_by_model")} {Text(sqlServer, null)} True",
                    $"{Named(sqlServer, "source_patch_id")} {intType} True",
                    $"{Named(sqlServer, "structure_hash")} {Text(sqlServer, 64)} False",
                    $"{Named(sqlServer, "stale_since")} {timeType} True",
                    $"{Named(sqlServer, "created_time")} {timeType} False"
                ],
                "an item holds names, ids, a hash, a model name and times; never the description text");
        table.ForeignKeys.Should().BeEmpty("the items follow the other learning rows keyed by a data source: no foreign key");
        migration.UpOperations.Should().NotContain(x => x is AddForeignKeyOperation, "neither the items nor the patch's model has a foreign key");

        var columns = migration.UpOperations.OfType<AddColumnOperation>().ToList();
        columns.Select(x => $"{x.Schema}.{x.Table}.{x.Name} {x.ColumnType} {x.IsNullable} {x.DefaultValue ?? "none"}")
            .Should().BeEquivalentTo(
                [
                    $"beacon.{Named(sqlServer, "mcp_settings")}.{Named(sqlServer, "enable_doc_chunks_in_ask")} {boolType} False False",
                    $"beacon.{Named(sqlServer, "mcp_project_settings")}.{Named(sqlServer, "enable_doc_chunks_in_ask")} {boolType} True none",
                    $"beacon.{Named(sqlServer, "mcp_project_settings")}.{Named(sqlServer, "global_instruction")} {Text(sqlServer, 4000)} True none",
                    $"beacon.{Named(sqlServer, "mcp_documentation_patches")}.{Named(sqlServer, "generated_by_model")} {Text(sqlServer, null)} True none"
                ],
                "the setting ships off, a project inherits it and the global instruction, and no existing patch gets a made-up model");

        migration.UpOperations.OfType<CreateIndexOperation>().Select(x => $"{x.Table}({string.Join(",", x.Columns)}) {x.IsUnique}")
            .Should().Equal(
                $"{items}({Named(sqlServer, "data_source_id")},{Named(sqlServer, "schema_name")},{Named(sqlServer, "table_name")},{Named(sqlServer, "column_name")}) True");
        migration.UpOperations.Should().HaveCount(6);

        Signatures(migration.UpOperations)
            .Should().BeEquivalentTo(Signatures(differ.GetDifferences(before, target)), "Up is exactly the difference from the model before");
        Signatures(migration.DownOperations)
            .Should().BeEquivalentTo(Signatures(differ.GetDifferences(target, before)), "Down removes exactly what Up adds");
        var next = MigrationNamed(context, migrations, "_AddMcpAuditCallInfo");
        Signatures(differ.GetDifferences(target, Initialized(next.TargetModel!, initializer).GetRelationalModel()))
            .Should().BeEquivalentTo(
                Signatures(next.UpOperations),
                "this migration's target model differs from the next one's only by the next migration");
        migrations.Migrations.Keys
            .Order(StringComparer.Ordinal)
            .SkipWhile(x => !x.EndsWith(Suffix, StringComparison.Ordinal))
            .Skip(1)
            .First()
            .Should().EndWith("_AddMcpAuditCallInfo", "the next migration sorts right after it");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheModel_KeepsOneItemPerName_WithoutForeignKeys_AndTheProjectInstructionAsLongAsTheGlobalOne(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();

        var item = context.Model.FindEntityType(typeof(McpDescriptionItem))!;
        item.GetForeignKeys().Should().BeEmpty();
        item.GetNavigations().Should().BeEmpty();
        var unique = item.GetIndexes().Should().ContainSingle().Subject;
        unique.IsUnique.Should().BeTrue("one item per table or column description, so a refresh's re-insert of the catalog keeps it");
        unique.Properties.Select(x => x.Name)
            .Should().Equal(
                nameof(McpDescriptionItem.DataSourceId),
                nameof(McpDescriptionItem.SchemaName),
                nameof(McpDescriptionItem.TableName),
                nameof(McpDescriptionItem.ColumnName));
        item.FindProperty(nameof(McpDescriptionItem.ColumnName))!.IsNullable.Should().BeFalse("a table's own description has an empty column name, never null");
        new McpDescriptionItem().ColumnName.Should().BeEmpty();
        MaxLength<McpDescriptionItem>(context, nameof(McpDescriptionItem.SchemaName))
            .Should().Be(MaxLength<DatabaseMetadata>(context, nameof(DatabaseMetadata.SchemaName)), "names are sized as the catalog's");
        MaxLength<McpDescriptionItem>(context, nameof(McpDescriptionItem.TableName))
            .Should().Be(MaxLength<DatabaseMetadata>(context, nameof(DatabaseMetadata.TableName)));
        MaxLength<McpDescriptionItem>(context, nameof(McpDescriptionItem.ColumnName))
            .Should().Be(MaxLength<ColumnMetadata>(context, nameof(ColumnMetadata.ColumnName)));
        MaxLength<McpDescriptionItem>(context, nameof(McpDescriptionItem.StructureHash)).Should().Be(64, "a SHA-256 in hex");
        ((int)McpDescriptionSource.Curated).Should().Be(1);
        ((int)McpDescriptionSource.Generated).Should().Be(2);
        ((int)McpKnowledgeItemKind.TableDescription).Should().Be(4);
        ((int)McpKnowledgeItemKind.ColumnDescription).Should().Be(5);
        ((int)McpKnowledgeItemKind.DocChunk).Should().Be(6);

        context.Model.FindEntityType(typeof(McpDocumentationPatch))!.GetForeignKeys()
            .Should().NotContain(x => x.Properties.Any(y => y.Name == nameof(McpDocumentationPatch.GeneratedByModel)));
        context.Model.FindEntityType(typeof(McpDocumentationPatch))!.FindProperty(nameof(McpDocumentationPatch.GeneratedByModel))!.IsNullable
            .Should().BeTrue();

        var settings = context.Model.FindEntityType(typeof(McpSettingsEntity))!;
        settings.FindProperty(nameof(McpSettingsEntity.EnableDocChunksInAsk))!.GetDefaultValue().Should().Be(false);
        new McpSettingsEntity().EnableDocChunksInAsk.Should().BeFalse();
        MaxLength<McpProjectSettings>(context, nameof(McpProjectSettings.GlobalInstruction))
            .Should().Be(MaxLength<McpSettingsEntity>(context, nameof(McpSettingsEntity.GlobalInstruction)))
            .And.Be(4000);
    }

    private static int? MaxLength<TEntity>(BeaconContext context, string property)
    {
        return context.Model.FindEntityType(typeof(TEntity))!.FindProperty(property)!.GetMaxLength();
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
