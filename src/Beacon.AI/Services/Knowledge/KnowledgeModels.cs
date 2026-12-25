using Beacon.Core.Data.Enums;
using Beacon.Core.Models.Metadata;

namespace Beacon.AI.Services.Knowledge;

public record TableKnowledge
{
    public int DataSourceId { get; init; }
    public required string DataSourceName { get; init; }
    public required string SchemaName { get; init; }
    public required string TableName { get; init; }

    // Schema info
    public List<ColumnInfo> Columns { get; init; } = new();
    public List<IndexInfo> Indexes { get; init; } = new();
    public List<RelationshipInfo> Relationships { get; init; } = new();

    // AI-generated documentation
    public string? Description { get; init; }
    public string? BusinessPurpose { get; init; }

    // Code references (from GitHub scanner)
    public List<CodeReferenceInfo> CodeReferences { get; init; } = new();

    // Data quality
    public double? QualityScore { get; init; }
    public string? QualityTrend { get; init; }
    public List<QualityRuleInfo> QualityRules { get; init; } = new();

    // Usage patterns
    public int QueryCount { get; init; }
    public DateTime? LastQueried { get; init; }
}

public record ColumnInfo(string Name, string DataType, bool IsNullable, bool IsPrimaryKey, string? Description, string? ForeignKeyTable, string? ForeignKeyColumn);

public record IndexInfo(string Name, string Columns, bool IsUnique);

public record RelationshipInfo(string Type, string RelatedSchema, string RelatedTable, string ForeignKeyColumn, string ReferencedColumn);

public record CodeReferenceInfo(string FilePath, int? LineNumber, CodeReferenceType Type, string? ClassName, string? MethodName, string? Snippet);

public record QualityRuleInfo(string RuleType, string? ColumnName, bool Passed, string? Details);

public record DataSourceKnowledge
{
    public int DataSourceId { get; init; }
    public required string Name { get; init; }
    public DataSourceType DataSourceType { get; init; }
    public string? DatabaseEngine { get; init; }
    public int TableCount { get; init; }
    public double? OverallQualityScore { get; init; }
    public int CodeReferenceCount { get; init; }
    public bool HasDocumentation { get; init; }
    public List<SchemaOverview> Schemas { get; init; } = new();
}

public record SchemaOverview(string SchemaName, int TableCount, double? AvgQualityScore);

public record SearchResult
{
    public required string Type { get; init; } // "table", "column", "documentation", "imported_doc"
    public int DataSourceId { get; init; }
    public required string DataSourceName { get; init; }
    public required string SchemaName { get; init; }
    public required string TableName { get; init; }
    public string? ColumnName { get; init; }
    public string? Description { get; init; }
    public double Relevance { get; init; }

    /// <summary>
    /// Stable identity for documentation results: "docsection:{ProjectDocumentationSection.Id}" from
    /// BOTH arms — the keyword arm emits the section's own id, the semantic arm the chunk's
    /// <c>McpDocChunk.SourceSectionId</c> (their shared ancestor) — so the same section retrieved by
    /// both arms fuses into one result. RRF fusion dedupes on it when present — the truncated 200-char
    /// <see cref="Description"/> preview alone would collapse two distinct docs sharing a prefix into
    /// one result. Null for table/column results.
    /// </summary>
    public string? DocIdentity { get; init; }

    /// <summary>Relative path of a host-imported document ("imported_doc" results only).</summary>
    public string? DocumentPath { get; init; }

    /// <summary>Title of a host-imported document ("imported_doc" results only).</summary>
    public string? DocumentTitle { get; init; }

    /// <summary>
    /// The type of the documentation section a "documentation" result comes from — the keyword arm's own section, the
    /// semantic arm's chunk's source section — so a prompt built from it can tell a section that can list values discovered
    /// in the data (<see cref="ProjectDocSectionTypes.ListingValues"/>). Null for every other result, and for a
    /// "documentation" result whose section was not found in the project (<see cref="MayListValues"/> covers it).
    /// </summary>
    public ProjectDocSectionType? SectionType { get; init; }

    /// <summary>
    /// Whether the result's text may list values found in the data, which makes it row data
    /// (<c>Beacon:Mcp:ForbidRowDataToLlm</c>): cut from a section that can list them, or without a section type unless its
    /// kind comes from no documentation section (a table, a column, an imported document).
    /// </summary>
    internal bool MayListValues => SectionType?.ListsValues() ?? Type is not ("table" or "column" or "imported_doc");
}

public record LineageInfo
{
    public required string SchemaName { get; init; }
    public required string TableName { get; init; }
    public List<LineageNode> WrittenBy { get; init; } = new();
    public List<LineageNode> ReadBy { get; init; } = new();
    public List<LineageNode> RelatedTables { get; init; } = new();
}

public record LineageNode(string Type, string Name, string? Detail);

public record SmartSchemaContext
{
    public required string FullContext { get; init; }
    public bool UsedSmartRetrieval { get; init; }
    public List<string> RelevantTables { get; init; } = [];
    public int TotalTableCount { get; init; }
    /// <summary>
    /// Database engine dialect string (e.g. "PostgreSQL", "SqlServer") for SQL parsing.
    /// </summary>
    public string? DatabaseDialect { get; init; }

    /// <summary>
    /// <c>DataSource.HostManagedKey</c> when the source is a host-exposed DbContext, so every gate evaluation of the
    /// generated SQL (repairs included) applies the host policy and its masked columns.
    /// </summary>
    public string? HostManagedKey { get; init; }

    /// <summary>
    /// The database the source's connection is configured for (its catalog on Databricks, its project on BigQuery): every
    /// gate evaluation of the generated SQL refuses a name qualified with any other. Null allows no database qualifier.
    /// </summary>
    public string? ConfiguredDatabase { get; init; }

    /// <summary>
    /// Schema catalog for pre-execution validation.
    /// Keys: lowercase table name AND lowercase "schema.table". Values: lowercase column names.
    /// </summary>
    public Dictionary<string, HashSet<string>> SchemaCatalog { get; init; } = [];

    /// <summary>
    /// True when related tables were dropped to stay inside the detailed-table cap. The rendered context
    /// states the omitted count so a partial neighbourhood is never mistaken for a complete one
    /// (pgGraph's <c>capped := true</c> contract).
    /// </summary>
    public bool Capped { get; init; }

    /// <summary>Number of related tables omitted by the cap. Zero when <see cref="Capped"/> is false.</summary>
    public int OmittedTableCount { get; init; }

    /// <summary>
    /// Join paths between the retrieved tables, rendered into <see cref="FullContext"/> as explicit join
    /// chains so the model is not left to infer joins from foreign-key columns alone.
    /// </summary>
    public IReadOnlyList<SchemaJoinPath> JoinPaths { get; init; } = [];

    /// <summary>
    /// Every relationship the data source declares: the registered ones and each foreign-key column of the stored
    /// catalog. <see cref="JoinPaths"/> is only what the prompt shows (bounded, shortest paths), so the semantic
    /// linter's UNDECLARED_JOIN check reads this list too and never flags a join the catalog lists as a foreign key.
    /// </summary>
    public IReadOnlyList<SchemaJoinStep> DeclaredJoins { get; init; } = [];

    /// <summary>
    /// Primary-key column set per table, keyed like <see cref="SchemaCatalog"/> (lowercase <c>table</c>
    /// and lowercase <c>schema.table</c>; values are lowercase column names). Feeds the semantic
    /// linter's FANOUT_AGGREGATE check.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> PrimaryKeyCatalog { get; init; } =
        new Dictionary<string, IReadOnlySet<string>>();

    /// <summary>
    /// The row-derived data a prompt built from this context can carry (<c>LlmRowDataCategories</c>): sample values when
    /// any column of the source shows them under the guardrails that apply, value matches when value grounding found
    /// some. Empty when the context carries none.
    /// </summary>
    public IReadOnlyList<string> RowDataCategories { get; init; } = [];

    /// <summary>Tables whose description <see cref="FullContext"/> carries in full or compact form.</summary>
    public int TablesShown { get; init; }

    /// <summary>
    /// Tables the ask schema-context budget (<c>Beacon:Mcp:Ceilings:AskSchemaContextChars</c>) left out of
    /// <see cref="FullContext"/>, most relevant first, as <c>schema.table</c> (the table name alone on an API source). The
    /// context names them on one line; a repair over SQL that reads one gets its exact schema. Empty under the budget.
    /// </summary>
    public IReadOnlyList<string> TablesNotShown { get; init; } = [];

    /// <summary>
    /// The golden cases, learned patterns and glossary terms <see cref="FullContext"/> carries, in context order. The items
    /// of a grounding block the budget left out are not listed. Empty when the context carries none.
    /// </summary>
    public IReadOnlyList<KnowledgeItemRef> KnowledgeItems { get; init; } = [];
}

public record LearnedPatternInfo(
    string PatternType,
    string TableName,
    string? ColumnName,
    string PatternContent,
    string? ExampleQuestion,
    string? ExampleSql,
    double Confidence,
    int Id = 0);

/// <summary>
/// One knowledge item an <c>ask</c> prompt carried: its kind, its id in its own table and its 1-based place in the prompt's
/// block of that kind, in rendered order. Ids only, never the item's text.
/// </summary>
public sealed record KnowledgeItemRef(McpKnowledgeItemKind Kind, int ItemId, int Rank);

/// <summary>A grounding block of an ask context and the knowledge items it renders, in rendered order.</summary>
internal sealed record KnowledgeBlock(string Text, IReadOnlyList<KnowledgeItemRef> Items)
{
    public static KnowledgeBlock Empty { get; } = new("", []);
}
