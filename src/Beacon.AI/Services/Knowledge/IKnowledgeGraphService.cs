using Beacon.Core.HostDocs;

namespace Beacon.AI.Services.Knowledge;

public interface IKnowledgeGraphService
{
    /// <summary>
    /// One table's knowledge. Documentation and code references come only from the caller's AUTHORIZED
    /// <paramref name="projectId"/>: a data source can be shared by several projects, and one project's documentation
    /// and repositories must never reach another's caller.
    /// </summary>
    Task<TableKnowledge> GetTableKnowledgeAsync(int dataSourceId, int projectId, string schemaName, string tableName, CancellationToken ct = default);

    /// <summary>
    /// One data source's overview. Its code-reference count and whether documentation exists come only from the
    /// caller's AUTHORIZED <paramref name="projectId"/>, for the same reason as on <see cref="GetTableKnowledgeAsync"/>.
    /// </summary>
    Task<DataSourceKnowledge> GetDataSourceKnowledgeAsync(int dataSourceId, int projectId, CancellationToken ct = default);

    /// <summary>
    /// Tables and columns matching <paramref name="query"/> in the data sources the caller's AUTHORIZED
    /// <paramref name="projectId"/> links: one of them when <paramref name="dataSourceId"/> is set (none when the project
    /// does not link it), otherwise all of them. A data source the project does not link is never searched.
    /// </summary>
    Task<List<SearchResult>> SearchAsync(string query, int projectId, int? dataSourceId = null, int maxResults = 20, CancellationToken ct = default);

    /// <summary>
    /// Tables, columns, generated documentation and imported documents of the caller's AUTHORIZED
    /// <paramref name="projectId"/> matching <paramref name="query"/>. The call states the audience it serves: only
    /// documents for that audience take part in the search, and an <paramref name="audience"/> narrower than the project
    /// (<see cref="DocumentAudienceScope.DocumentsOnly"/>) finds imported documents and nothing else.
    /// </summary>
    Task<List<SearchResult>> SearchProjectAsync(string query, int projectId, DocumentAudienceScope audience, int maxResults = 20, CancellationToken ct = default);

    /// <summary>
    /// One table's lineage. Code references come only from the repositories of the caller's AUTHORIZED
    /// <paramref name="projectId"/>, for the same reason as on <see cref="GetTableKnowledgeAsync"/>.
    /// </summary>
    Task<LineageInfo> GetLineageAsync(int dataSourceId, int projectId, string schemaName, string tableName, CancellationToken ct = default);

    /// <summary>
    /// The LLM context for one data source, or one of its tables. The data source must be linked to the caller's
    /// AUTHORIZED <paramref name="projectId"/> (<see cref="InvalidOperationException"/> otherwise), and a table's
    /// documentation comes from that project only, for the same reason as on <see cref="GetTableKnowledgeAsync"/>.
    /// </summary>
    Task<string> GetContextForLlmAsync(int dataSourceId, int projectId, string? schemaName = null, string? tableName = null, CancellationToken ct = default);
    Task<string> GetProjectContextForLlmAsync(int projectId, CancellationToken ct = default);
    Task<List<DataSourceKnowledge>> GetProjectDataSourcesAsync(int projectId, CancellationToken ct = default);
    /// <summary>
    /// Assembles the smart grounding context for an ask against one data source. The caller's
    /// AUTHORIZED <paramref name="projectId"/> is an explicit parameter (never derived from the data
    /// source): a data source can be shared by several projects, and project-scoped grounding
    /// (glossary terms, golden eval cases) must never leak across them. The data source must be linked to that
    /// project (<see cref="InvalidOperationException"/> otherwise). Grounding reads the data source under the strictest
    /// guardrails of the live projects that link it (value grounding, its probe budget, stored sample values, the PII
    /// patterns). <paramref name="liveValueProbes"/> is true only for a caller allowed to query the project: without it,
    /// value grounding resolves literals from stored sample values alone and runs no probe against the live data.
    /// </summary>
    Task<SmartSchemaContext> GetSmartContextForAskAsync(int dataSourceId, int projectId, string question, bool liveValueProbes, CancellationToken ct = default);

    /// <summary>
    /// Builds the schema catalog for a data source — the same
    /// <see cref="SmartSchemaContext.SchemaCatalog"/> shape <see cref="GetSmartContextForAskAsync"/>
    /// computes (keys: lowercase table name AND lowercase "schema.table"; values: lowercase column
    /// names) — WITHOUT the heavy LLM-context assembly. Use for pre-execution column validation. Empty when the caller's
    /// AUTHORIZED <paramref name="projectId"/> does not link the data source, so every table then fails the check.
    /// </summary>
    Task<Dictionary<string, HashSet<string>>> GetSchemaCatalogAsync(int dataSourceId, int projectId, CancellationToken ct = default);

    /// <summary>
    /// The full schema of the named tables of one data source, for a repair prompt. The data source must be linked to the
    /// caller's AUTHORIZED <paramref name="projectId"/> (<see cref="InvalidOperationException"/> otherwise).
    /// </summary>
    Task<string> GetTablesContextAsync(int dataSourceId, int projectId, IEnumerable<string> tableNames, CancellationToken ct = default);

    /// <summary>
    /// Selects the learned patterns to inject for an ask. The caller's AUTHORIZED
    /// <paramref name="projectId"/> is an explicit parameter for the same reason as on
    /// <see cref="GetSmartContextForAskAsync"/>: a data source can be shared by several projects and
    /// learned patterns are project-scoped — one project's mined lessons (which quote real questions
    /// and SQL) must never be injected into another project's context.
    /// </summary>
    Task<List<LearnedPatternInfo>> GetRelevantPatternsAsync(int dataSourceId, int projectId, List<string> tableNames, string? question = null, int maxPatterns = 10, int budgetChars = 1500, CancellationToken ct = default);

    /// <summary>
    /// Embeds the RAW question (doc chunks are embedded RAW at index time — no masking) and returns the
    /// top-K project documentation chunks nearest to it (Tier-3 ⑨), in similarity order, each with where it came from and
    /// how well it matched (<see cref="DocChunkHit"/>). Only the project's chunks are searched, and of a knowledge source's
    /// documents only those of a live, enabled source. The nearest chunks are returned however weak they are: a caller that
    /// wants relevant ones only applies a threshold to <see cref="DocChunkHit.Score"/>. Empty when the
    /// embedder is unavailable, semantic retrieval is disabled, nothing is indexed for the project, or a
    /// transient retrieval error occurs — the caller then falls back to char-truncated documentation.
    /// Only chunks a call serving <paramref name="audience"/> may return are ranked; one narrower than the project gets no
    /// chunk of generated documentation, and its caller must not fall back to the generated documentation either: an empty
    /// answer means no document was found.
    /// </summary>
    Task<IReadOnlyList<DocChunkHit>> GetRelevantDocChunksAsync(int projectId, string question, DocumentAudienceScope audience, int topK, CancellationToken ct = default);

    /// <summary>
    /// As <see cref="GetRelevantDocChunksAsync"/>, but only chunks that cannot list values found in the data
    /// (<see cref="DocChunkHit.MayListValues"/> false): the at most <paramref name="topK"/> nearest of those, in similarity
    /// order. Code that builds an LLM prompt calls it while row data may not reach the LLM provider
    /// (<c>Beacon:Mcp:ForbidRowDataToLlm</c>), so the chunks that are left out do not use up the limit. Beacon's service
    /// looks for them among a bounded number of the nearest chunks, so a safe chunk far down the ranking can still be
    /// missed. The default takes the nearest <paramref name="topK"/> chunks and leaves the others out of them, which can
    /// return fewer than exist. A decorator forwards this member, or it gets that default.
    /// </summary>
    async Task<IReadOnlyList<DocChunkHit>> GetRelevantDocChunksWithoutListedValuesAsync(int projectId, string question, DocumentAudienceScope audience, int topK, CancellationToken ct = default)
    {
        var hits = await GetRelevantDocChunksAsync(projectId, question, audience, topK, ct);

        return hits
            .Where(x => !x.MayListValues)
            .ToList();
    }
}

/// <summary>
/// A documentation chunk retrieved for the knowledge-answer path. <see cref="ContextualBlurb"/> is the
/// LLM-generated situating sentence (Tier-3 ⑩) when contextual retrieval indexed it, otherwise null.
/// <para>
/// The chunk's text, titles, path and source key are data, a knowledge source's written outside Beacon: before a title, path
/// or source key enters a prompt or a tool result, render it through <see cref="PromptData.OneLine"/>.
/// </para>
/// </summary>
public record DocChunkHit(string ChunkText, string? ContextualBlurb)
{
    /// <summary>The chunk's <c>McpDocChunk.Id</c>; a rebuilt chunk gets a new one.</summary>
    public int ChunkId { get; init; }

    /// <summary>
    /// The type of the documentation section the chunk was cut from; null for a chunk of an imported document, and for a
    /// chunk whose section was not found (<see cref="FromSection"/> tells the two apart).
    /// </summary>
    public ProjectDocSectionType? SectionType { get; init; }

    /// <summary>Whether the chunk names the documentation section it was cut from; false for a chunk of an imported document.</summary>
    public bool FromSection { get; init; }

    /// <summary>
    /// Whether the chunk was cut from an imported document, which lists no values Beacon read from the data. A service that
    /// returns such a chunk sets it: without it, and without a <see cref="SectionType"/>, the chunk's origin is not known, so
    /// it counts as one that may list values (<see cref="MayListValues"/>). A chunk that also names a section
    /// (<see cref="FromSection"/>) is judged by the section.
    /// </summary>
    public bool FromImportedDocument { get; init; }

    /// <summary>
    /// Whether the chunk may list values found in the data, which makes its text row data
    /// (<c>Beacon:Mcp:ForbidRowDataToLlm</c>): cut from a section that can list them, or without a section type unless it is
    /// marked as an imported document's (<see cref="FromImportedDocument"/>) and names no section.
    /// </summary>
    public bool MayListValues => SectionType?.ListsValues() ?? (FromSection || !FromImportedDocument);

    /// <summary>The title of that documentation section; null for a chunk of an imported document, and when the section was not found.</summary>
    public string? SectionTitle { get; init; }

    /// <summary>The title of the imported document the chunk was cut from; null for a chunk of generated documentation.</summary>
    public string? DocumentTitle { get; init; }

    /// <summary>The imported document's path (a knowledge source's page id); null for a chunk of generated documentation.</summary>
    public string? DocumentPath { get; init; }

    /// <summary>The key of the registration or knowledge source the document came from; null for a chunk of generated documentation.</summary>
    public string? SourceKey { get; init; }

    /// <summary>The https link to the document's page; null when it has none that may be rendered (<c>ImportedDocumentSource.LinkOf</c>).</summary>
    public string? SourceLink { get; init; }

    /// <summary>
    /// The cosine similarity of the chunk to the question, at most 1 (the same meaning on every database); null when it
    /// could not be computed. What counts as a strong match depends on the embedding model.
    /// </summary>
    public double? Score { get; init; }

    /// <summary>
    /// Which searches find the chunk. Chunks are retrieved by the vector search alone, so a hit is
    /// <see cref="DocChunkMatch.Vector"/>, or <see cref="DocChunkMatch.Both"/> when its text, or its document's title or
    /// path, also contains one of the question's search terms.
    /// </summary>
    public DocChunkMatch MatchedBy { get; init; }
}

/// <summary>The searches that find a <see cref="DocChunkHit"/>.</summary>
[Flags]
public enum DocChunkMatch
{
    /// <summary>Not stated: a hit Beacon's search did not build.</summary>
    None = 0,

    /// <summary>A search term of the question occurs in it.</summary>
    Keyword = 1,

    /// <summary>Its embedding is among the nearest to the question's.</summary>
    Vector = 2,

    /// <summary>Both.</summary>
    Both = Keyword | Vector
}
