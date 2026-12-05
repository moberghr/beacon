using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Metadata;
using Beacon.Core.Models.Metadata;
using Beacon.Core.Services;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.Metadata;

/// <summary>
/// The in-place merge of a refreshed catalog into the stored metadata: what the scan finds again keeps its row (and id),
/// names are paired exactly first and then ignoring case without ever merging two objects into one row, and EF's change
/// tracker sees no insert, delete or column update for an unchanged catalog. No database (§4.7).
/// </summary>
[TestFixture]
public class StoredCatalogMergerTests
{
    private const int DataSourceId = 7;
    private static readonly DateTime Now = new(2026, 12, 5, 8, 0, 0, DateTimeKind.Utc);

    [Test]
    public void TablesWhoseNamesDifferOnlyByCase_AreNeverMergedIntoOneRow()
    {
        var orders = Table(1, "sales", "orders", Column(11, "id", 1));

        var result = StoredCatalogMerger.Merge(DataSourceId, [orders], [Extracted("sales", "Orders", ("id", 1)), Extracted("sales", "orders", ("id", 1))], Now);

        orders.TableName.Should().Be("orders", "the exact name keeps its row");
        result.AddedTables.Should().ContainSingle().Which.TableName.Should().Be("Orders", "the other table is a table of its own");
        result.RemovedTables.Should().BeEmpty();
        result.Tables.Should().HaveCount(2);
        result.RepeatedTables.Should().Be(0);
    }

    [Test]
    public void ATableAndColumnWhoseNamesChangedOnlyInCase_KeepTheirRows()
    {
        var orders = Table(1, "Sales", "Orders", Column(11, "Id", 1));

        var result = StoredCatalogMerger.Merge(DataSourceId, [orders], [Extracted("sales", "orders", ("id", 1))], Now);

        orders.SchemaName.Should().Be("sales");
        orders.TableName.Should().Be("orders");
        orders.Columns.Should().ContainSingle().Which.ColumnName.Should().Be("id");
        orders.Columns.Single().Id.Should().Be(11);
        result.AddedTables.Should().BeEmpty();
        result.RemovedTables.Should().BeEmpty();
        result.RemovedColumns.Should().BeEmpty();
    }

    [Test]
    public void ATableTheCatalogListsTwice_IsStoredOnce_FromItsFirstListing()
    {
        var result = StoredCatalogMerger.Merge(DataSourceId, [], [Extracted("sales", "orders", ("id", 1)), Extracted("sales", "orders", ("id", 1), ("status", 2))], Now);

        result.AddedTables.Should().ContainSingle().Which.Columns.Should().ContainSingle();
        result.Tables.Should().ContainSingle();
        result.RepeatedTables.Should().Be(1);
    }

    // Column names carry no unique index: a name the catalog repeats stays a row per listing, paired in order.
    [Test]
    public void RepeatedColumnNames_StaySeparateRows_PairedInIdOrder()
    {
        var first = Column(11, "id", 1);
        var second = Column(12, "id", 2);
        var orders = Table(1, "sales", "orders", second, first);

        var result = StoredCatalogMerger.Merge(DataSourceId, [orders], [Extracted("sales", "orders", ("id", 5), ("id", 6))], Now);

        first.OrdinalPosition.Should().Be(5);
        second.OrdinalPosition.Should().Be(6);
        orders.Columns.Should().HaveCount(2);
        result.RemovedColumns.Should().BeEmpty();

        var again = StoredCatalogMerger.Merge(DataSourceId, [orders], [Extracted("sales", "orders", ("id", 1))], Now);

        again.RemovedColumns.Should().Equal([second], "the later row of the repeated name goes");
        orders.Columns.Should().Equal(first);
    }

    [Test]
    public void Indexes_AreMergedByName()
    {
        var kept = new IndexMetadata { Id = 31, DatabaseMetadataId = 1, IndexName = "ix_status", Columns = ["status"] };
        var dropped = new IndexMetadata { Id = 32, DatabaseMetadataId = 1, IndexName = "ix_old", Columns = ["id"] };
        var orders = Table(1, "sales", "orders", Column(11, "id", 1));
        orders.Indexes = [kept, dropped];
        var extracted = Extracted("sales", "orders", ("id", 1)) with
        {
            Indexes = [new IndexMetadataDto("ix_status", true, false, ["status", "id"]), new IndexMetadataDto("ix_new", false, false, ["id"])]
        };

        var result = StoredCatalogMerger.Merge(DataSourceId, [orders], [extracted], Now);

        orders.Indexes.Select(x => (x.Id, x.IndexName)).Should().Equal((31, "ix_status"), (0, "ix_new"));
        kept.IsUnique.Should().BeTrue();
        kept.Columns.Should().Equal("status", "id");
        result.RemovedIndexes.Should().Equal(dropped);
    }

    // The tracked rows of an unchanged catalog: only the table's refresh time is written, no column or index row.
    [Test]
    public void UnchangedCatalog_LeavesEveryTrackedColumnAndIndexUnchanged()
    {
        using var context = new RecordingBeaconContext(new Dictionary<Type, object>(), []);
        var orders = Table(1, "sales", "orders", Column(11, "id", 1), Column(12, "status", 2));
        orders.Indexes = [new IndexMetadata { Id = 31, DatabaseMetadataId = 1, IndexName = "ix_status", Columns = ["status"] }];
        context.Attach(orders);
        var extracted = Extracted("sales", "orders", ("id", 1), ("status", 2)) with
        {
            Indexes = [new IndexMetadataDto("ix_status", false, false, ["status"])]
        };

        var result = StoredCatalogMerger.Merge(DataSourceId, [orders], [extracted], Now);
        context.ChangeTracker.DetectChanges();

        result.AddedTables.Should().BeEmpty();
        context.ChangeTracker.Entries()
            .Where(x => x.Entity is not DatabaseMetadata)
            .Select(x => x.State)
            .Should().HaveCount(3).And.OnlyContain(x => x == EntityState.Unchanged);
        context.Entry(orders).Properties
            .Where(x => x.IsModified)
            .Select(x => x.Metadata.Name)
            .Should().Equal(nameof(DatabaseMetadata.LastRefreshed));
    }

    [Test]
    public void AChangedNewAndDroppedColumn_AreAnUpdateAnInsertAndADelete_OnTheTrackedTable()
    {
        using var context = new RecordingBeaconContext(new Dictionary<Type, object>(), []);
        var id = Column(11, "id", 1);
        var status = Column(12, "status", 2);
        var legacy = Column(13, "legacy", 3);
        var orders = Table(1, "sales", "orders", id, status, legacy);
        context.Attach(orders);
        var extracted = new TableMetadataDto(
            "sales",
            "orders",
            [
                new ColumnMetadataDto("id", "text", true, false, false, 1, null, null, null, null, null),
                new ColumnMetadataDto("status", "varchar", true, false, false, 2, null, null, null, null, null),
                new ColumnMetadataDto("total", "numeric", true, false, false, 3, null, null, null, null, null)
            ],
            [],
            null);

        var result = StoredCatalogMerger.Merge(DataSourceId, [orders], [extracted], Now);
        context.ChangeTracker.DetectChanges();

        context.Entry(id).State.Should().Be(EntityState.Unchanged);
        context.Entry(status).State.Should().Be(EntityState.Modified);
        context.Entry(status).Properties
            .Where(x => x.IsModified)
            .Select(x => x.Metadata.Name)
            .Should().Equal(nameof(ColumnMetadata.DataType));
        context.Entry(legacy).State.Should().Be(EntityState.Deleted, "a column taken out of its table is deleted");
        result.RemovedColumns.Should().Equal(legacy);
        var total = orders.Columns.Should().ContainSingle(x => x.ColumnName == "total").Subject;
        context.Entry(total).State.Should().Be(EntityState.Added, "a column new to a tracked table is inserted with it");
    }

    // A table the catalog no longer lists is deleted with its tracked columns and indexes (cascade), as the service removes it;
    // a kept table's rows are untouched.
    [Test]
    public void ARemovedTable_IsDeletedWithItsColumnsAndIndexes_AndAKeptTablesRowsStayUnchanged()
    {
        using var context = NpgsqlTestContext.Create();
        var keptColumn = Column(11, "id", 1);
        var keptIndex = new IndexMetadata { Id = 31, DatabaseMetadataId = 1, IndexName = "ix_id", Columns = ["id"] };
        var kept = Table(1, "sales", "orders", keptColumn);
        kept.Indexes = [keptIndex];
        var droppedColumns = new[] { Column(21, "id", 1, tableId: 2), Column(22, "note", 2, tableId: 2) };
        var droppedIndex = new IndexMetadata { Id = 41, DatabaseMetadataId = 2, IndexName = "ix_note", Columns = ["note"] };
        var dropped = Table(2, "sales", "orders_2019", droppedColumns);
        dropped.Indexes = [droppedIndex];
        context.Attach(kept);
        context.Attach(dropped);
        var extracted = Extracted("sales", "orders", ("id", 1)) with
        {
            Indexes = [new IndexMetadataDto("ix_id", false, false, ["id"])]
        };

        var result = StoredCatalogMerger.Merge(DataSourceId, [kept, dropped], [extracted], Now);
        context.ColumnMetadata.RemoveRange(result.RemovedColumns);
        context.IndexMetadata.RemoveRange(result.RemovedIndexes);
        context.DatabaseMetadata.RemoveRange(result.RemovedTables);
        context.ChangeTracker.DetectChanges();

        result.RemovedTables.Should().Equal(dropped);
        context.Entry(dropped).State.Should().Be(EntityState.Deleted);
        context.Entry(droppedColumns[0]).State.Should().Be(EntityState.Deleted, "a dropped table's columns go with it");
        context.Entry(droppedColumns[1]).State.Should().Be(EntityState.Deleted);
        context.Entry(droppedIndex).State.Should().Be(EntityState.Deleted, "a dropped table's indexes go with it");
        context.Entry(keptColumn).State.Should().Be(EntityState.Unchanged);
        context.Entry(keptIndex).State.Should().Be(EntityState.Unchanged);
        context.Entry(kept).State.Should().Be(EntityState.Modified, "only its refresh time moves");
    }

    // The index columns are a primitive collection (an array on PostgreSQL, value-converted on SQL Server): the same names in
    // a new array are no change, other names are.
    [TestCase(Provider.PostgreSql)]
    [TestCase(Provider.SqlServer)]
    public void IndexesOfAKeptTable_AreUnchangedModifiedDeletedOrAdded_OnTheTrackedTable(Provider provider)
    {
        using var context = Context(provider);
        var same = new IndexMetadata { Id = 31, DatabaseMetadataId = 1, IndexName = "ix_status", Columns = ["status"] };
        var changed = new IndexMetadata { Id = 32, DatabaseMetadataId = 1, IndexName = "ix_id", Columns = ["id"] };
        var removed = new IndexMetadata { Id = 33, DatabaseMetadataId = 1, IndexName = "ix_old", Columns = ["id"] };
        var orders = Table(1, "sales", "orders", Column(11, "id", 1), Column(12, "status", 2));
        orders.Indexes = [same, changed, removed];
        context.Attach(orders);
        var extracted = Extracted("sales", "orders", ("id", 1), ("status", 2)) with
        {
            Indexes =
            [
                new IndexMetadataDto("ix_status", false, false, ["status"]),
                new IndexMetadataDto("ix_id", false, false, ["id", "status"]),
                new IndexMetadataDto("ix_new", false, false, ["status"])
            ]
        };

        var result = StoredCatalogMerger.Merge(DataSourceId, [orders], [extracted], Now);
        context.IndexMetadata.RemoveRange(result.RemovedIndexes);
        context.ChangeTracker.DetectChanges();

        context.Entry(same).State.Should().Be(EntityState.Unchanged, "the same names in a new array are no change");
        context.Entry(changed).State.Should().Be(EntityState.Modified);
        context.Entry(changed).Properties
            .Where(x => x.IsModified)
            .Select(x => x.Metadata.Name)
            .Should().Equal(nameof(IndexMetadata.Columns));
        context.Entry(removed).State.Should().Be(EntityState.Deleted);
        var added = orders.Indexes.Should().ContainSingle(x => x.IndexName == "ix_new").Subject;
        context.Entry(added).State.Should().Be(EntityState.Added);
    }

    // The refresh's tracked load of the stored catalog (DatabaseMetadataService.StoreMetadataAsync): the tables of one data
    // source, their columns and indexes in separate statements, so no column is repeated once per index.
    [Test]
    public void StoredCatalogLoad_Translates()
    {
        using var context = NpgsqlTestContext.Create();

        var sql = context.DatabaseMetadata
            .Include(x => x.Columns)
            .Include(x => x.Indexes)
            .Where(x => x.DataSourceId == DataSourceId)
            .AsSplitQuery()
            .ToQueryString();

        sql.Should().Contain("FROM beacon.database_metadata").And.Contain("data_source_id").And.Contain("archived_time IS NULL");
        sql.Should().NotContain("column_metadata", "the columns are read by a statement of their own");
    }

    [Test]
    public void StoredCatalogLoad_TranslatesOnSqlServer()
    {
        using var context = SqlServerTestContext.Create();

        var sql = context.DatabaseMetadata
            .Include(x => x.Columns)
            .Include(x => x.Indexes)
            .Where(x => x.DataSourceId == DataSourceId)
            .AsSplitQuery()
            .ToQueryString();

        sql.Should().Contain("FROM [beacon].[DatabaseMetadata]").And.Contain("[DataSourceId]").And.Contain("[ArchivedTime] IS NULL");
        sql.Should().NotContain("ColumnMetadata", "the columns are read by a statement of their own");
    }

    private static DatabaseMetadata Table(int id, string schema, string table, params ColumnMetadata[] columns)
    {
        return new DatabaseMetadata
        {
            Id = id,
            DataSourceId = DataSourceId,
            SchemaName = schema,
            TableName = table,
            LastRefreshed = Now.AddDays(-1),
            Columns = columns.ToList()
        };
    }

    // A stored column as Extracted describes one: data type "text", nullable.
    private static ColumnMetadata Column(int id, string name, int ordinal, int tableId = 1)
    {
        return new ColumnMetadata
        {
            Id = id,
            DatabaseMetadataId = tableId,
            ColumnName = name,
            DataType = "text",
            IsNullable = true,
            OrdinalPosition = ordinal
        };
    }

    private static BeaconContext Context(Provider provider)
    {
        return provider == Provider.SqlServer
            ? SqlServerTestContext.Create()
            : NpgsqlTestContext.Create();
    }

    private static TableMetadataDto Extracted(string schema, string table, params (string Name, int Ordinal)[] columns)
    {
        return new TableMetadataDto(
            schema,
            table,
            columns
                .Select(x => new ColumnMetadataDto(x.Name, "text", true, false, false, x.Ordinal, null, null, null, null, null))
                .ToList(),
            [],
            null);
    }

    public enum Provider
    {
        PostgreSql,
        SqlServer
    }
}
