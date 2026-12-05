using System.Text.Json;
using Beacon.Core.Data.Entities.Base;
using Beacon.Core.Data.Entities.Metadata;
using Beacon.Core.Models.Metadata;

namespace Beacon.Core.Services;

/// <summary>
/// What one merge changed. <see cref="Tables"/> are the tables as stored (a table the catalog listed more than once only
/// once). The caller adds <see cref="AddedTables"/> and removes the dropped rows; a column or index new to a kept table is
/// already in that table's collection.
/// </summary>
internal sealed record StoredCatalogMergeResult(
    IReadOnlyList<TableMetadataDto> Tables,
    List<DatabaseMetadata> AddedTables,
    List<DatabaseMetadata> RemovedTables,
    List<ColumnMetadata> RemovedColumns,
    List<IndexMetadata> RemovedIndexes,
    int RepeatedTables);

/// <summary>
/// Merges a refreshed catalog into a data source's stored metadata in place, so a table, column or index the scan finds
/// again keeps its row and id (the metadata embeddings are keyed by those ids). Every field a refresh stores is taken from
/// the scan (the curated descriptions already applied by the caller), exactly as a re-insert would store it; only the row's
/// id, parent and creation time are kept. Pure: operates on the loaded entities only; the service owns the query and the
/// unit of work.
/// </summary>
/// <remarks>
/// Names are paired exactly (ordinal) first, then, among what is left, ignoring case (as curated descriptions and
/// description items compare them), each name in order: the catalog's order against the stored rows' id order. So two
/// objects whose names differ only by case are never merged into one row, and a name whose case alone changed keeps its
/// row. A table listed more than once (same schema and name, exactly) is stored once, from its first listing; the
/// data source's table names are unique. Repeated column names stay separate rows, as they always were.
/// The repeated-table rule is an exact-name rule: two listings that differ only by case are stored as two rows, which a
/// case-insensitive metadata store refuses on its unique index, and the save then fails as a whole (nothing is left half written).
/// </remarks>
internal static class StoredCatalogMerger
{
    private static readonly NameKeyComparer[] PairingComparers =
    [
        new(StringComparer.Ordinal),
        new(StringComparer.OrdinalIgnoreCase)
    ];

    public static StoredCatalogMergeResult Merge(
        int dataSourceId,
        IReadOnlyList<DatabaseMetadata> stored,
        IReadOnlyList<TableMetadataDto> extracted,
        DateTime now)
    {
        var tables = new List<TableMetadataDto>(extracted.Count);
        var listed = new HashSet<(string, string)>();
        foreach (var table in extracted)
        {
            if (listed.Add((table.SchemaName, table.TableName)))
            {
                tables.Add(table);
            }
        }

        var pairing = Pair(stored, tables, x => (x.SchemaName, x.TableName), x => (x.SchemaName, x.TableName));
        var removedColumns = new List<ColumnMetadata>();
        var removedIndexes = new List<IndexMetadata>();
        foreach (var (row, table) in pairing.Pairs)
        {
            row.SchemaName = table.SchemaName;
            row.TableName = table.TableName;
            row.TableDescription = table.Description;

            // An unchanged catalog still updates one row per table for this timestamp, and nothing else.
            row.LastRefreshed = now;
            MergeColumns(row, table.Columns, removedColumns);
            MergeIndexes(row, table.Indexes, removedIndexes);
        }

        var added = pairing.Unmatched
            .Select(x => ToTable(dataSourceId, x, now))
            .ToList();

        return new StoredCatalogMergeResult(tables, added, pairing.Unused, removedColumns, removedIndexes, extracted.Count - tables.Count);
    }

    private static void MergeColumns(DatabaseMetadata row, IReadOnlyList<ColumnMetadataDto> columns, List<ColumnMetadata> removed)
    {
        var pairing = Pair(row.Columns, columns, x => (x.ColumnName, string.Empty), x => (x.ColumnName, string.Empty));
        foreach (var (column, extracted) in pairing.Pairs)
        {
            column.ColumnName = extracted.ColumnName;
            column.DataType = extracted.DataType;
            column.IsNullable = extracted.IsNullable;
            column.IsPrimaryKey = extracted.IsPrimaryKey;
            column.IsForeignKey = extracted.IsForeignKey;
            column.OrdinalPosition = extracted.OrdinalPosition;
            column.ForeignKeyTable = extracted.ForeignKeyTable;
            column.ForeignKeyColumn = extracted.ForeignKeyColumn;
            column.ForeignKeySchema = extracted.ForeignKeySchema;
            column.ForeignKeyConstraintName = extracted.ForeignKeyConstraintName;
            column.ForeignKeys = ColumnForeignKeys.Serialize(extracted.ForeignKeys);
            column.DefaultValue = extracted.DefaultValue;
            column.MaxLength = extracted.MaxLength;
            column.Description = extracted.Description;
            column.SampleValues = SerializeSampleValues(extracted.SampleValues);
            column.SampleValuesComplete = extracted.SampleValuesComplete;
        }

        foreach (var column in pairing.Unused)
        {
            row.Columns.Remove(column);
            removed.Add(column);
        }

        foreach (var extracted in pairing.Unmatched)
        {
            row.Columns.Add(ToColumn(extracted));
        }
    }

    private static void MergeIndexes(DatabaseMetadata row, IReadOnlyList<IndexMetadataDto> indexes, List<IndexMetadata> removed)
    {
        var pairing = Pair(row.Indexes, indexes, x => (x.IndexName, string.Empty), x => (x.IndexName, string.Empty));
        foreach (var (index, extracted) in pairing.Pairs)
        {
            index.IndexName = extracted.IndexName;
            index.IsUnique = extracted.IsUnique;
            index.IsPrimaryKey = extracted.IsPrimaryKey;

            // A new array with the same names is no change.
            if (!index.Columns.SequenceEqual(extracted.Columns))
            {
                index.Columns = extracted.Columns;
            }
        }

        foreach (var index in pairing.Unused)
        {
            row.Indexes.Remove(index);
            removed.Add(index);
        }

        foreach (var extracted in pairing.Unmatched)
        {
            row.Indexes.Add(ToIndex(extracted));
        }
    }

    // Pairs each extracted entry with at most one stored row and each stored row with at most one entry: by exact name, then
    // ignoring case, each name's entries in order against its rows in id order. Returns the pairs and what is left on each side.
    private static Pairing<TStored, TExtracted> Pair<TStored, TExtracted>(
        IEnumerable<TStored> stored,
        IReadOnlyList<TExtracted> extracted,
        Func<TStored, (string, string)> storedKey,
        Func<TExtracted, (string, string)> extractedKey)
        where TStored : BaseEntity
    {
        var rows = stored
            .OrderBy(x => x.Id)
            .ToList();
        var matched = new HashSet<TStored>(ReferenceEqualityComparer.Instance);
        var pairs = new List<(TStored Stored, TExtracted Extracted)>();
        IReadOnlyList<TExtracted> remaining = extracted;
        foreach (var comparer in PairingComparers)
        {
            var available = rows
                .Where(x => !matched.Contains(x))
                .GroupBy(storedKey, comparer)
                .ToDictionary(x => x.Key, x => new Queue<TStored>(x), comparer);
            var unmatched = new List<TExtracted>();
            foreach (var entry in remaining)
            {
                if (available.TryGetValue(extractedKey(entry), out var queue) && queue.TryDequeue(out var row))
                {
                    matched.Add(row);
                    pairs.Add((row, entry));
                    continue;
                }

                unmatched.Add(entry);
            }

            remaining = unmatched;
        }

        var unused = rows
            .Where(x => !matched.Contains(x))
            .ToList();

        return new Pairing<TStored, TExtracted>(pairs, remaining, unused);
    }

    private static DatabaseMetadata ToTable(int dataSourceId, TableMetadataDto table, DateTime now)
    {
        return new DatabaseMetadata
        {
            DataSourceId = dataSourceId,
            SchemaName = table.SchemaName,
            TableName = table.TableName,
            TableDescription = table.Description,
            LastRefreshed = now,
            Columns = table.Columns
                .Select(ToColumn)
                .ToList(),
            Indexes = table.Indexes
                .Select(ToIndex)
                .ToList()
        };
    }

    private static ColumnMetadata ToColumn(ColumnMetadataDto column)
    {
        return new ColumnMetadata
        {
            ColumnName = column.ColumnName,
            DataType = column.DataType,
            IsNullable = column.IsNullable,
            IsPrimaryKey = column.IsPrimaryKey,
            IsForeignKey = column.IsForeignKey,
            OrdinalPosition = column.OrdinalPosition,
            ForeignKeyTable = column.ForeignKeyTable,
            ForeignKeyColumn = column.ForeignKeyColumn,
            ForeignKeySchema = column.ForeignKeySchema,
            ForeignKeyConstraintName = column.ForeignKeyConstraintName,
            ForeignKeys = ColumnForeignKeys.Serialize(column.ForeignKeys),
            DefaultValue = column.DefaultValue,
            MaxLength = column.MaxLength,
            Description = column.Description,
            SampleValues = SerializeSampleValues(column.SampleValues),
            SampleValuesComplete = column.SampleValuesComplete
        };
    }

    private static IndexMetadata ToIndex(IndexMetadataDto index)
    {
        return new IndexMetadata
        {
            IndexName = index.IndexName,
            IsUnique = index.IsUnique,
            IsPrimaryKey = index.IsPrimaryKey,
            Columns = index.Columns
        };
    }

    private static string? SerializeSampleValues(IReadOnlyList<string>? sampleValues)
    {
        return sampleValues is { Count: > 0 }
            ? JsonSerializer.Serialize(sampleValues)
            : null;
    }

    private sealed record Pairing<TStored, TExtracted>(
        List<(TStored Stored, TExtracted Extracted)> Pairs,
        IReadOnlyList<TExtracted> Unmatched,
        List<TStored> Unused);

    // Compares a name key (schema and table, or a column or index name and nothing) part by part.
    private sealed class NameKeyComparer(StringComparer names) : IEqualityComparer<(string, string)>
    {
        public bool Equals((string, string) x, (string, string) y) => names.Equals(x.Item1, y.Item1) && names.Equals(x.Item2, y.Item2);

        public int GetHashCode((string, string) obj) => HashCode.Combine(names.GetHashCode(obj.Item1), names.GetHashCode(obj.Item2));
    }
}
