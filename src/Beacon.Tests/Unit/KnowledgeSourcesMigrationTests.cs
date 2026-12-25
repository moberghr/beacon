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
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.PostgreSql;
using Beacon.Core.SqlServer;
using Beacon.Core.Worker;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// The migration behind knowledge sources, checked offline on both providers (nothing connects, nothing is migrated): it
/// creates the knowledge sources table with its credentials column, its project foreign key (cascade) and index, adds the
/// source columns to the imported documents with a restricting foreign key and an index on the source id, runs no SQL, and
/// is exactly the difference between the model before it and its target model; Down is exactly the way back; the model has
/// no pending changes.
/// </summary>
[TestFixture]
public class KnowledgeSourcesMigrationTests
{
    private const string Suffix = "_AddKnowledgeSources";

    [TestCase(false)]
    [TestCase(true)]
    public void TheMigration_CreatesTheTableAndTheDocumentColumns_Up_AndRemovesThemDown(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();
        var sources = Named(sqlServer, "project_knowledge_sources");
        var documents = Named(sqlServer, "project_imported_documents");

        var migration = MigrationNamed(context, migrations, Suffix);
        var previous = MigrationNamed(context, migrations, "_AddMcpAuditCallInfo");
        var before = Initialized(previous.TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        migration.UpOperations.Should().NotContain(x => x is SqlOperation, "nothing is backfilled or rewritten");
        migration.DownOperations.Should().NotContain(x => x is SqlOperation);

        var table = migration.UpOperations.OfType<CreateTableOperation>().Should().ContainSingle().Subject;
        table.Name.Should().Be(sources);
        table.Schema.Should().Be("beacon");
        table.Columns.Select(x => x.Name).Should().BeEquivalentTo(
            new[] { "id", "project_id", "type", "name", "base_url", "space_keys", "label_filter", "root_page_id", "encrypted_credentials", "last_synced_time", "last_full_pass_time", "disabled_time", "created_by_user_id", "created_time", "archived_time" }
                .Select(x => Named(sqlServer, x)));
        table.Columns.Single(x => x.Name == Named(sqlServer, "encrypted_credentials")).IsNullable.Should().BeFalse("a source always has its credentials");
        table.Columns.Single(x => x.Name == Named(sqlServer, "name")).MaxLength.Should().Be(ProjectKnowledgeSource.MaxNameLength);
        table.Columns.Single(x => x.Name == Named(sqlServer, "base_url")).MaxLength.Should().Be(ProjectKnowledgeSource.MaxBaseUrlLength);
        table.Columns.Single(x => x.Name == Named(sqlServer, "space_keys")).MaxLength.Should().Be(ProjectKnowledgeSource.MaxSpaceKeysLength);
        table.Columns.Single(x => x.Name == Named(sqlServer, "label_filter")).MaxLength.Should().Be(ProjectKnowledgeSource.MaxLabelFilterLength);
        table.Columns.Single(x => x.Name == Named(sqlServer, "root_page_id")).MaxLength.Should().Be(ProjectKnowledgeSource.MaxRootPageIdLength);
        table.ForeignKeys.Should().ContainSingle().Which.Should().Match<AddForeignKeyOperation>(x =>
            x.PrincipalTable == Named(sqlServer, "projects") && x.OnDelete == ReferentialAction.Cascade && x.Columns.Single() == Named(sqlServer, "project_id"));

        var added = migration.UpOperations.OfType<AddColumnOperation>().ToList();
        added.Select(x => $"{x.Table}.{x.Name}").Should().BeEquivalentTo(
            new[] { "knowledge_source_id", "source_modified_time", "source_url", "source_version" }.Select(x => $"{documents}.{Named(sqlServer, x)}"));
        added.Should().OnlyContain(x => x.IsNullable, "documents imported from files carry no source columns");
        added.Single(x => x.Name == Named(sqlServer, "source_url")).MaxLength.Should().Be(ProjectImportedDocument.MaxSourceUrlLength);

        migration.UpOperations.OfType<CreateIndexOperation>().Select(x => $"{x.Table}({string.Join(",", x.Columns)})")
            .Should().BeEquivalentTo(
                [
                    $"{sources}({Named(sqlServer, "project_id")})",
                    $"{sources}({Named(sqlServer, "project_id")},{Named(sqlServer, "name")})",
                    $"{documents}({Named(sqlServer, "knowledge_source_id")})"
                ]);
        var uniqueName = migration.UpOperations.OfType<CreateIndexOperation>()
            .Where(x => x.Columns.Length == 2)
            .Should().ContainSingle().Subject;
        uniqueName.IsUnique.Should().BeTrue("a name is unique among a project's live sources");
        uniqueName.Filter.Should().Be(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL", "a removed source's name can be used again");
        var documentKey = migration.UpOperations.OfType<AddForeignKeyOperation>().Should().ContainSingle().Subject;
        documentKey.Table.Should().Be(documents);
        documentKey.PrincipalTable.Should().Be(sources);
        documentKey.OnDelete.Should().Be(ReferentialAction.Restrict, "a source with documents is archived, never deleted under them");

        migration.DownOperations.OfType<DropTableOperation>().Select(x => x.Name).Should().Equal(sources);
        migration.DownOperations.OfType<DropColumnOperation>().Select(x => $"{x.Table}.{x.Name}").Should().BeEquivalentTo(
            new[] { "knowledge_source_id", "source_modified_time", "source_url", "source_version" }.Select(x => $"{documents}.{Named(sqlServer, x)}"));
        migration.DownOperations.OfType<DropForeignKeyOperation>().Should().ContainSingle().Which.Table.Should().Be(documents);

        Names(migration.UpOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(before, target)), "Up is exactly the difference from the model before");
        Names(migration.DownOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(target, before)), "Down removes exactly what Up adds");
        context.Database.HasPendingModelChanges().Should().BeFalse("the snapshot matches the model");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ThePushMigration_MakesTheSiteColumnsOptional_AndAddsThePushKeyTheContentBytesAndTheKeyList(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();
        var sources = Named(sqlServer, "project_knowledge_sources");
        var keys = Named(sqlServer, "project_knowledge_source_api_keys");

        var migration = MigrationNamed(context, migrations, "_AddPushKnowledgeSources");
        var before = Initialized(MigrationNamed(context, migrations, "_AddExternalAccessSource").TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        migration.UpOperations.Should().NotContain(x => x is SqlOperation, "nothing is backfilled or rewritten");
        var altered = migration.UpOperations.OfType<AlterColumnOperation>().ToList();
        altered.Select(x => $"{x.Table}.{x.Name}").Should().BeEquivalentTo(
            new[] { "base_url", "space_keys", "encrypted_credentials" }.Select(x => $"{sources}.{Named(sqlServer, x)}"));
        altered.Should().OnlyContain(x => x.IsNullable && !x.OldColumn.IsNullable, "a push source has no site, scope or credentials");
        migration.UpOperations.OfType<AddColumnOperation>().Select(x => $"{x.Table}.{x.Name}:{x.IsNullable}").Should().BeEquivalentTo(
            [$"{sources}.{Named(sqlServer, "push_key")}:True", $"{Named(sqlServer, "project_imported_documents")}.{Named(sqlServer, "content_bytes")}:True"]);

        var table = migration.UpOperations.OfType<CreateTableOperation>().Should().ContainSingle().Subject;
        table.Name.Should().Be(keys);
        table.Schema.Should().Be("beacon");
        table.ForeignKeys.Select(x => x.PrincipalTable).Should().BeEquivalentTo([sources, Named(sqlServer, "api_key_credentials")]);
        table.ForeignKeys.Should().OnlyContain(x => x.OnDelete == ReferentialAction.Cascade);

        var unique = migration.UpOperations.OfType<CreateIndexOperation>()
            .Where(x => x.IsUnique)
            .ToDictionary(x => $"{x.Table}({string.Join(",", x.Columns)})", x => x.Filter);
        unique.Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            [$"{sources}({Named(sqlServer, "project_id")},{Named(sqlServer, "push_key")})"] = sqlServer
                ? "[ArchivedTime] IS NULL AND [PushKey] IS NOT NULL"
                : "archived_time IS NULL AND push_key IS NOT NULL",
            [$"{keys}({Named(sqlServer, "knowledge_source_id")},{Named(sqlServer, "api_key_id")})"] = null
        });

        Names(migration.UpOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(before, target)), "Up is exactly the difference from the model before");
        Names(migration.DownOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(target, before)), "Down removes exactly what Up adds");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheQuestionAnswerMigration_AddsOneIndex_AllowingOneLiveSourceOfTheTypePerProject(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();

        var migration = MigrationNamed(context, migrations, "_AddQuestionAnswerSource");

        var index = migration.UpOperations.Should().ContainSingle().Which.Should().BeOfType<CreateIndexOperation>().Subject;
        index.Table.Should().Be(Named(sqlServer, "project_knowledge_sources"));
        index.Columns.Should().Equal(Named(sqlServer, "project_id"));
        index.IsUnique.Should().BeTrue();
        index.Filter.Should().Be(sqlServer ? "[ArchivedTime] IS NULL AND [Type] = 3" : "archived_time IS NULL AND type = 3");
        migration.DownOperations.Should().ContainSingle().Which.Should().BeOfType<DropIndexOperation>().Which.Name.Should().Be(index.Name);
        context.Model.FindEntityType(typeof(ProjectKnowledgeSource))!.GetIndexes()
            .Should().Contain(x => x.Properties.Count == 1 && !x.IsUnique, "the plain project index stays");
    }

    // Every stored source, host document and API key keeps today's behaviour: the value they get is the project audience.
    [TestCase(false, "integer")]
    [TestCase(true, "int")]
    public void TheAudienceMigration_AddsThreeColumns_ThatExistingRowsReadAsTheProjectAudience(bool sqlServer, string type)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();

        var migration = MigrationNamed(context, migrations, "_AddDocumentAudience");
        var before = Initialized(MigrationNamed(context, migrations, "_AddQuestionAnswerSource").TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        migration.UpOperations.Should().AllBeOfType<AddColumnOperation>("no row is rewritten");
        var added = migration.UpOperations.Cast<AddColumnOperation>().ToList();
        added.Select(x => $"{x.Schema}.{x.Table}.{x.Name}").Should().BeEquivalentTo(
            $"beacon.{Named(sqlServer, "project_knowledge_sources")}.{Named(sqlServer, "audience")}",
            $"beacon.{Named(sqlServer, "project_imported_documents")}.{Named(sqlServer, "host_audience")}",
            $"beacon.{Named(sqlServer, "api_key_credentials")}.{Named(sqlServer, "max_document_audience")}");
        added.Should().OnlyContain(x => !x.IsNullable && x.ColumnType == type);
        added.Should().OnlyContain(x => Equals(x.DefaultValue, (int)DocumentAudience.Project));

        Names(migration.UpOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(before, target)), "Up is exactly the difference from the model before");
        Names(migration.DownOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(target, before)), "Down removes exactly what Up adds");
        context.Database.HasPendingModelChanges().Should().BeFalse("the snapshot matches the model");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheUploadMigration_AddsOneTable_WithOneWaitingFilePerSource(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();

        var migration = MigrationNamed(context, migrations, "_AddDocumentUploads");
        var before = Initialized(MigrationNamed(context, migrations, "_AddDocumentAudience").TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        migration.UpOperations.Should().HaveCount(2, "no existing table changes");
        var table = migration.UpOperations.OfType<CreateTableOperation>().Should().ContainSingle().Subject;
        table.Name.Should().Be(Named(sqlServer, "project_document_uploads"));
        table.ForeignKeys.Should().ContainSingle().Which.OnDelete.Should().Be(ReferentialAction.Cascade);
        var index = migration.UpOperations.OfType<CreateIndexOperation>().Should().ContainSingle().Subject;
        index.Columns.Should().Equal(Named(sqlServer, "knowledge_source_id"));
        index.IsUnique.Should().BeTrue();

        Names(migration.UpOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(before, target)), "Up is exactly the difference from the model before");
        Names(migration.DownOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(target, before)), "Down removes exactly what Up adds");
        context.Database.HasPendingModelChanges().Should().BeFalse("the snapshot matches the model");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheUploadBindingMigration_AddsOneEmptyColumn(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();

        var migration = MigrationNamed(context, migrations, "_BindDocumentUploadsToTasks");
        var before = Initialized(MigrationNamed(context, migrations, "_AddDocumentUploads").TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        var added = migration.UpOperations.Should().ContainSingle().Which.Should().BeOfType<AddColumnOperation>().Subject;
        (added.Table, added.Name, added.IsNullable).Should().Be((Named(sqlServer, "project_document_uploads"), Named(sqlServer, "task_id"), true));
        Names(migration.UpOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(before, target)), "Up is exactly the difference from the model before");
        Names(migration.DownOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(target, before)), "Down removes exactly what Up adds");
        context.Database.HasPendingModelChanges().Should().BeFalse("the snapshot matches the model");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheSuggestionMigration_AddsOneTable_ThatGoesWithItsProject(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();

        var migration = MigrationNamed(context, migrations, "_AddKnowledgeSuggestions");
        var before = Initialized(MigrationNamed(context, migrations, "_BindDocumentUploadsToTasks").TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        migration.UpOperations.Should().HaveCount(2, "no existing table changes");
        var table = migration.UpOperations.OfType<CreateTableOperation>().Should().ContainSingle().Subject;
        table.Name.Should().Be(Named(sqlServer, "project_knowledge_suggestions"));
        table.ForeignKeys.Should().ContainSingle().Which.OnDelete.Should().Be(ReferentialAction.Cascade);
        migration.UpOperations.OfType<CreateIndexOperation>().Should().ContainSingle()
            .Which.Columns.Should().Equal(Named(sqlServer, "project_id"), Named(sqlServer, "kind"));

        Names(migration.UpOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(before, target)), "Up is exactly the difference from the model before");
        Names(migration.DownOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(target, before)), "Down removes exactly what Up adds");
        context.Database.HasPendingModelChanges().Should().BeFalse("the snapshot matches the model");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheModel_ReadsTheSourceColumnsAsOptional(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var source = context.Model.FindEntityType(typeof(ProjectKnowledgeSource))!;
        var document = context.Model.FindEntityType(typeof(ProjectImportedDocument))!;

        source.FindProperty(nameof(ProjectKnowledgeSource.EncryptedCredentials))!.IsNullable.Should().BeTrue("a push source has none");
        document.GetForeignKeys().Single(x => x.PrincipalEntityType == source).DeleteBehavior.Should().Be(DeleteBehavior.Restrict);
        document.GetIndexes().Should().Contain(x => x.Properties.Single().Name == nameof(ProjectImportedDocument.KnowledgeSourceId));
        var uniqueName = source.GetIndexes()
            .Where(x => x.Properties.Count == 2)
            .Where(x => x.Properties[1].Name == nameof(ProjectKnowledgeSource.Name))
            .Should().ContainSingle().Subject;
        source.GetIndexes().Should().Contain(x => x.IsUnique && x.Properties.Count == 2 && x.Properties[1].Name == nameof(ProjectKnowledgeSource.PushKey), "a push key is unique among a project's live sources");
        uniqueName.Properties.Select(x => x.Name).Should().Equal(nameof(ProjectKnowledgeSource.ProjectId), nameof(ProjectKnowledgeSource.Name));
        uniqueName.IsUnique.Should().BeTrue();
        uniqueName.GetFilter().Should().Be(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
    }

    // PostgreSQL names tables and columns in snake_case; SQL Server keeps the model's PascalCase.
    private static string Named(bool sqlServer, string name)
    {
        return sqlServer
            ? string.Concat(name.Split('_').Select(x => char.ToUpperInvariant(x[0]) + x[1..]))
            : name;
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheWebsiteMigration_AddsTheReadMode_Up_AndRemovesItDown(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();
        var column = $"{Named(sqlServer, "project_knowledge_sources")}.{Named(sqlServer, "website_mode")}";

        var migration = MigrationNamed(context, migrations, "_AddWebsiteKnowledgeSources");
        var before = Initialized(MigrationNamed(context, migrations, "_AddKnowledgeSuggestions").TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        Names(migration.UpOperations).Should().Equal($"add {column}:True");
        Names(migration.DownOperations).Should().Equal($"drop {column}");
        Names(migration.UpOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(before, target)));
        Names(migration.DownOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(target, before)));
        context.Database.HasPendingModelChanges().Should().BeFalse("the snapshot matches the model");
    }

    // Existing rows: a plain ASCII path is filled by the migration, where the database folds as .NET does; the rest stay null.
    [TestCase(false)]
    [TestCase(true)]
    public void TheCanonicalPathMigration_AddsTheColumnAndTwoIndexes_AndFillsAsciiPathsOnly(bool sqlServer)
    {
        using var provider = BuildProvider(sqlServer);
        using var context = provider.GetRequiredService<IDbContextFactory<BeaconContext>>().CreateDbContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();
        var documents = Named(sqlServer, "project_imported_documents");

        var migration = MigrationNamed(context, migrations, "_AddDocumentCanonicalPath");
        var before = Initialized(MigrationNamed(context, migrations, "_AddWebsiteKnowledgeSources").TargetModel!, initializer).GetRelationalModel();
        var target = Initialized(migration.TargetModel!, initializer).GetRelationalModel();

        var column = migration.UpOperations[0].Should().BeOfType<AddColumnOperation>().Subject;
        (column.Table, column.Name, column.IsNullable, column.MaxLength).Should().Be((documents, Named(sqlServer, "canonical_path"), true, ProjectImportedDocument.MaxPathLength));
        var fill = migration.UpOperations[1].Should().BeOfType<SqlOperation>("the rows are filled before the index is built").Subject;
        fill.Sql.Should().Contain("[^ -~]", "only printable ASCII").And.Contain(sqlServer ? "UPPER(Path COLLATE Latin1_General_BIN2)" : "upper(path COLLATE \"C\")", "whatever the database's collation");
        var indexes = migration.UpOperations.Skip(2).Cast<CreateIndexOperation>().ToList();
        indexes.Select(x => $"{string.Join(",", x.Columns)}|{x.IsUnique}|{x.Filter}").Should().BeEquivalentTo(
            $"{Named(sqlServer, "project_id")},{Named(sqlServer, "canonical_path")}|False|",
            $"{Named(sqlServer, "project_id")},{Named(sqlServer, "source_key")},{Named(sqlServer, "archived_time")},{Named(sqlServer, "content_bytes")}|False|{(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL")}");

        Names(migration.UpOperations.Where(x => x is not SqlOperation)).Should().BeEquivalentTo(Names(differ.GetDifferences(before, target)), "Up is exactly the difference from the model before");
        Names(migration.DownOperations).Should().BeEquivalentTo(Names(differ.GetDifferences(target, before)), "Down removes exactly what Up adds");
        context.Database.HasPendingModelChanges().Should().BeFalse("the snapshot matches the model");
    }

    // What each operation touches, by kind, table and name: enough to see that two lists change the same things.
    private static List<string> Names(IEnumerable<MigrationOperation> operations)
    {
        return operations
            .Select(x => x switch
            {
                CreateTableOperation table => $"create {table.Name} [{string.Join(",", table.Columns.Select(y => $"{y.Name}:{y.IsNullable}").Order(StringComparer.Ordinal))}]",
                AddColumnOperation column => $"add {column.Table}.{column.Name}:{column.IsNullable}",
                AddForeignKeyOperation key => $"fk {key.Name} {key.Table}->{key.PrincipalTable} {key.OnDelete}",
                CreateIndexOperation index => $"index {index.Name} {index.Table}({string.Join(",", index.Columns)}) {index.IsUnique} {index.Filter}",
                DropTableOperation table => $"drop {table.Name}",
                DropColumnOperation column => $"drop {column.Table}.{column.Name}",
                DropIndexOperation index => $"drop index {index.Name}",
                DropForeignKeyOperation key => $"drop fk {key.Name}",
                _ => x.GetType().Name
            })
            .ToList();
    }

    private static Migration MigrationNamed(BeaconContext context, IMigrationsAssembly migrations, string suffix)
    {
        var id = migrations.Migrations.Keys.Single(x => x.EndsWith(suffix, StringComparison.Ordinal));

        return migrations.CreateMigration(migrations.Migrations[id], context.Database.ProviderName!);
    }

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
