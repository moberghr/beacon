using System.Security.Cryptography;
using System.Text;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Services;
using Beacon.Core.Services.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Beacon.Core.HostDocs;

/// <summary>
/// What a write does with the stored documents of a source key that it does not list. The caller always says which:
/// the writer never infers that a list is complete.
/// </summary>
public enum ImportedDocumentRemoval
{
    /// <summary>
    /// The listed documents are everything the source holds now: every live document under the source key that is not
    /// listed is archived.
    /// </summary>
    CompleteSet = 1,

    /// <summary>
    /// The listed documents are part of the source: only they, and the set's <see cref="ImportedDocumentSet.RemovePaths"/>,
    /// are touched.
    /// </summary>
    PartialSet = 2
}

/// <summary>One document as its importer produced it.</summary>
/// <param name="Path">The document's identity under its source key (a relative file path, a page id).</param>
/// <param name="Content">Markdown body, frontmatter removed.</param>
/// <param name="FrontmatterJson">Frontmatter as a JSON object, or null.</param>
public sealed record ImportedDocumentInput(string Path, string Title, string Content, string? FrontmatterJson)
{
    /// <summary>The hash compared to skip an unchanged document; null stores the SHA-256 (hex) of <see cref="Content"/>.</summary>
    public string? ContentHash { get; init; }

    public int? KnowledgeSourceId { get; init; }

    public string? SourceUrl { get; init; }

    public string? SourceVersion { get; init; }

    public DateTime? SourceModifiedTime { get; init; }
}

/// <summary>The documents of one source key in one write, and what happens to the ones it does not list.</summary>
public sealed record ImportedDocumentSet(
    string SourceKey,
    IReadOnlyList<ImportedDocumentInput> Documents,
    ImportedDocumentRemoval Removal)
{
    /// <summary>
    /// Paths under <see cref="SourceKey"/> to archive in this write whatever <see cref="Removal"/> says (a page that is
    /// gone or no longer readable). A path may not also be listed in <see cref="Documents"/>.
    /// </summary>
    public IReadOnlyCollection<string> RemovePaths { get; init; } = [];
}

/// <summary>Counts of one write: documents inserted, rewritten (changed, renamed or restored), left alone, archived.</summary>
public sealed record ImportedDocumentWriteResult(int Added, int Updated, int Unchanged, int Removed, int ChunksWritten)
{
    /// <summary>
    /// The embedding re-index after the write did not complete (it failed, or the caller cancelled it after the save): the
    /// documents are saved and keyword-searchable, and the recurring re-index embeds them.
    /// </summary>
    public bool ReindexFailed { get; init; }

    /// <summary>
    /// A knowledge source the write was for is removed (archived), gone or of another project: nothing was written, and
    /// every count is zero.
    /// </summary>
    public bool KnowledgeSourceGone { get; init; }
}

/// <summary>
/// The chunks of a project's imported documents and the vectors of those chunks: what is dropped when a document is
/// rewritten, archived or wiped. One selection for every path that drops them.
/// </summary>
internal static class ImportedDocumentChunks
{
    public static IQueryable<McpDocChunk> Of(BeaconContext context, int projectId, IReadOnlyCollection<int> documentIds)
    {
        return context.McpDocChunks
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.ImportedDocumentId != null)
            .Where(x => documentIds.Contains(x.ImportedDocumentId!.Value));
    }

    public static IQueryable<McpEmbedding> EmbeddingsOf(BeaconContext context, int projectId, IReadOnlyCollection<int> chunkIds)
    {
        return context.McpEmbeddings
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.OwnerType == McpEmbeddingOwnerType.DocChunk)
            .Where(x => chunkIds.Contains(x.OwnerId));
    }
}

/// <summary>
/// Stores imported documents (<see cref="ProjectImportedDocument"/>) and their keyword-searchable chunks
/// (<see cref="McpDocChunk"/>) for one project. Shared by the host docs import and the knowledge source sync.
/// </summary>
public interface IImportedDocumentWriter
{
    /// <summary>
    /// Upserts every set's documents, keyed by (project, source key, path) compared ignoring case as SQL Server's unique
    /// index compares them, archives what each set's removal says, re-chunks every new or rewritten document, and
    /// re-indexes the project's embeddings when anything changed. A set touches only documents of the given project
    /// under its own source key. One unit of work: a single save for the whole call, none when nothing changed.
    /// </summary>
    Task<ImportedDocumentWriteResult> WriteAsync(int projectId, IReadOnlyList<ImportedDocumentSet> sets, CancellationToken cancellationToken);
}

/// <summary>
/// An unchanged document (same hash, title, frontmatter and source columns, same path casing, live) is not rewritten and
/// keeps its chunks. A new, changed, renamed-by-case or returning document is (re)written, its old chunks and their
/// embeddings dropped and its content chunked again; an archived document's chunks and embeddings are dropped. Archived
/// rows count as present, so a returning document un-archives its row instead of inserting a duplicate. Logs ids and
/// counts only, never content, titles or URLs (§1.11).
/// </summary>
internal sealed class ImportedDocumentWriter(
    IDbContextFactory<BeaconContext> contextFactory,
    IMcpSettingsProvider settingsProvider,
    ILogger<ImportedDocumentWriter> logger,
    IDocChunkIndexingService? docChunkIndexingService = null) : IImportedDocumentWriter
{
    public async Task<ImportedDocumentWriteResult> WriteAsync(
        int projectId,
        IReadOnlyList<ImportedDocumentSet> sets,
        CancellationToken cancellationToken)
    {
        Validate(sets);

        var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId, cancellationToken);
        var knowledgeSourceIds = KnowledgeSourceIdsOf(sets);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        SetsWritten? written = null;
        if (knowledgeSourceIds.Count == 0)
        {
            written = await WriteSetsAsync(context, projectId, sets, settings.DocChunkWindowSentences, settings.DocChunkOverlapSentences, cancellationToken);
        }
        else
        {
            // A knowledge source's documents are written only while the source is live and of this project: its row is
            // taken first, in the write's own transaction, as a removal takes it. A removal that committed first leaves
            // nothing to write; one that comes later waits for this write and then wipes what it wrote.
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                context.ChangeTracker.Clear();
                written = null;
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

                var taken = await KnowledgeSourceRemoval.TakeLiveAsync(context, knowledgeSourceIds, projectId, cancellationToken);
                if (taken != knowledgeSourceIds.Count)
                {
                    return;
                }

                written = await WriteSetsAsync(context, projectId, sets, settings.DocChunkWindowSentences, settings.DocChunkOverlapSentences, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });
        }

        if (written == null)
        {
            logger.LogInformation(
                "Imported documents of project {ProjectId} were not written: a knowledge source they belong to is removed, gone or of another project.",
                projectId);

            return new ImportedDocumentWriteResult(0, 0, 0, 0, 0) { KnowledgeSourceGone = true };
        }

        if (!written.Saved)
        {
            return new ImportedDocumentWriteResult(0, 0, written.Unchanged, 0, 0);
        }

        // Embeddings are an enrichment: the chunks are already searchable by keyword, and the recurring doc-chunk re-index
        // embeds anything this call could not. Neither a failure nor a cancellation fails the write that just committed (or
        // host startup); the result says so.
        var reindexed = await DocChunkReindex.AfterWriteAsync(docChunkIndexingService, projectId, logger, cancellationToken);

        return new ImportedDocumentWriteResult(written.Added, written.Updated, written.Unchanged, written.Removed, written.ChunksWritten)
        {
            ReindexFailed = !reindexed
        };
    }

    // The knowledge sources a write is for: the ones its documents name and the ones whose source key a set carries.
    private static List<int> KnowledgeSourceIdsOf(IReadOnlyList<ImportedDocumentSet> sets)
    {
        var ids = new HashSet<int>();
        foreach (var set in sets)
        {
            if (KnowledgeSourceSyncService.KnowledgeSourceIdOf(set.SourceKey) is { } keyed)
            {
                ids.Add(keyed);
            }

            foreach (var document in set.Documents)
            {
                if (document.KnowledgeSourceId is { } named)
                {
                    ids.Add(named);
                }
            }
        }

        return ids.ToList();
    }

    // Upserts, archives and re-chunks in the given context with one save, none when nothing changed.
    private static async Task<SetsWritten> WriteSetsAsync(
        BeaconContext context,
        int projectId,
        IReadOnlyList<ImportedDocumentSet> sets,
        int windowSentences,
        int overlapSentences,
        CancellationToken cancellationToken)
    {
        var sourceKeys = sets
            .Select(x => x.SourceKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var loweredSourceKeys = sourceKeys
            .Select(x => x.ToLowerInvariant())
            .Distinct()
            .ToList();

        // Archived rows count as present: the unique (ProjectId, SourceKey, Path) index covers them, so a returning
        // document is un-archived rather than inserted. lower() only narrows the read; the scope is the source key
        // compared ignoring case (below), so no other source's rows are ever touched.
        var loaded = await context.ProjectImportedDocuments
            .IgnoreQueryFilters()
            .Where(x => x.ProjectId == projectId)
            .Where(x => loweredSourceKeys.Contains(x.SourceKey.ToLower()))
            .ToListAsync(cancellationToken);

        var existing = loaded
            .Where(x => sourceKeys.Contains(x.SourceKey))
            .ToList();

        // Case-insensitive, like the unique index on SQL Server. Rows that already collide that way (possible on
        // PostgreSQL, whose index is case-sensitive) keep the first match; the others are archived under a complete set.
        var existingByKey = new Dictionary<(string SourceKey, string Path), ProjectImportedDocument>(DocumentKeyComparer.Instance);
        foreach (var row in existing.OrderBy(x => x.ArchivedTime == null ? 0 : 1).ThenBy(x => x.Id))
        {
            existingByKey.TryAdd((row.SourceKey, row.Path), row);
        }

        var matchedIds = new HashSet<int>();

        var now = DateTime.UtcNow;
        var added = new List<ProjectImportedDocument>();
        var rechunk = new List<ProjectImportedDocument>();
        var dropChunksFor = new List<int>();
        var unchanged = 0;

        foreach (var set in sets)
        {
            foreach (var input in set.Documents)
            {
                var contentHash = input.ContentHash ?? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input.Content)));
                if (!existingByKey.TryGetValue((set.SourceKey, input.Path), out var document))
                {
                    var created = new ProjectImportedDocument
                    {
                        ProjectId = projectId,
                        SourceKey = set.SourceKey,
                        Path = input.Path,
                        Title = input.Title,
                        ContentHash = contentHash,
                        Content = input.Content,
                        FrontmatterJson = input.FrontmatterJson,
                        ImportedTime = now,
                        KnowledgeSourceId = input.KnowledgeSourceId,
                        SourceUrl = input.SourceUrl,
                        SourceVersion = input.SourceVersion,
                        SourceModifiedTime = input.SourceModifiedTime
                    };
                    added.Add(created);
                    rechunk.Add(created);
                    continue;
                }

                matchedIds.Add(document.Id);
                var renamed = document.SourceKey != set.SourceKey || document.Path != input.Path;
                if (document.ArchivedTime == null && !renamed && IsUnchanged(document, input, contentHash))
                {
                    unchanged++;
                    continue;
                }

                document.Unarchive();
                document.SourceKey = set.SourceKey;
                document.Path = input.Path;
                document.Title = input.Title;
                document.ContentHash = contentHash;
                document.Content = input.Content;
                document.FrontmatterJson = input.FrontmatterJson;
                document.ImportedTime = now;
                document.KnowledgeSourceId = input.KnowledgeSourceId;
                document.SourceUrl = input.SourceUrl;
                document.SourceVersion = input.SourceVersion;
                document.SourceModifiedTime = input.SourceModifiedTime;
                rechunk.Add(document);
                dropChunksFor.Add(document.Id);
            }
        }

        var removals = sets
            .Select(x => (x.SourceKey, x.Removal, Paths: x.RemovePaths.ToHashSet(StringComparer.OrdinalIgnoreCase)))
            .ToList();

        var archived = existing
            .Where(x => x.ArchivedTime == null)
            .Where(x => !matchedIds.Contains(x.Id))
            .Where(x => removals
                .Where(y => StringComparer.OrdinalIgnoreCase.Equals(y.SourceKey, x.SourceKey))
                .Any(y => y.Removal == ImportedDocumentRemoval.CompleteSet || y.Paths.Contains(x.Path)))
            .ToList();

        foreach (var document in archived)
        {
            document.Archive();
            dropChunksFor.Add(document.Id);
        }

        if (added.Count == 0 && rechunk.Count == 0 && archived.Count == 0)
        {
            return new SetsWritten(0, 0, unchanged, 0, 0);
        }

        await RemoveChunksAsync(context, projectId, dropChunksFor, cancellationToken);

        var chunks = new List<McpDocChunk>();
        foreach (var document in rechunk)
        {
            var texts = DocumentChunker.Chunk(document.Content, windowSentences, overlapSentences);
            for (var i = 0; i < texts.Count; i++)
            {
                chunks.Add(new McpDocChunk
                {
                    ProjectId = projectId,
                    SourceSectionId = 0,
                    ImportedDocument = document,
                    ChunkText = texts[i],
                    SortOrder = i
                });
            }
        }

        context.ProjectImportedDocuments.AddRange(added);
        context.McpDocChunks.AddRange(chunks);

        await context.SaveChangesAsync(cancellationToken);

        return new SetsWritten(added.Count, rechunk.Count - added.Count, unchanged, archived.Count, chunks.Count);
    }

    private static void Validate(IReadOnlyList<ImportedDocumentSet> sets)
    {
        // Messages name positions and limits only, never a key, path, title or URL (§1.11).
        var documentKeys = new HashSet<(string SourceKey, string Path)>(DocumentKeyComparer.Instance);
        for (var i = 0; i < sets.Count; i++)
        {
            var set = sets[i];
            if (!Enum.IsDefined(set.Removal))
            {
                throw new ArgumentException($"Imported document set {i}: choose a removal mode explicitly.", nameof(sets));
            }

            if (string.IsNullOrWhiteSpace(set.SourceKey) || set.SourceKey.Length > ProjectImportedDocument.MaxSourceKeyLength)
            {
                throw new ArgumentException($"Imported document set {i}: the source key must be 1 to {ProjectImportedDocument.MaxSourceKeyLength} characters.", nameof(sets));
            }

            var removePaths = set.RemovePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var j = 0; j < set.Documents.Count; j++)
            {
                var document = set.Documents[j];
                if (string.IsNullOrWhiteSpace(document.Path) || document.Path.Length > ProjectImportedDocument.MaxPathLength)
                {
                    throw new ArgumentException($"Imported document set {i}, document {j}: the path must be 1 to {ProjectImportedDocument.MaxPathLength} characters.", nameof(sets));
                }

                if (document.SourceUrl?.Length > ProjectImportedDocument.MaxSourceUrlLength)
                {
                    throw new ArgumentException($"Imported document set {i}, document {j}: the source URL is longer than {ProjectImportedDocument.MaxSourceUrlLength} characters.", nameof(sets));
                }

                if (document.SourceVersion?.Length > ProjectImportedDocument.MaxSourceVersionLength)
                {
                    throw new ArgumentException($"Imported document set {i}, document {j}: the source version is longer than {ProjectImportedDocument.MaxSourceVersionLength} characters.", nameof(sets));
                }

                if (!documentKeys.Add((set.SourceKey, document.Path)))
                {
                    throw new ArgumentException($"Imported document set {i}, document {j}: another document has the same source key and path (compared ignoring case).", nameof(sets));
                }

                if (removePaths.Contains(document.Path))
                {
                    throw new ArgumentException($"Imported document set {i}, document {j}: the path is listed both to write and to remove.", nameof(sets));
                }
            }
        }
    }

    // What one write saved; Saved is false when nothing changed and nothing was saved.
    private sealed record SetsWritten(int Added, int Updated, int Unchanged, int Removed, int ChunksWritten)
    {
        public bool Saved => Added + Updated + Removed > 0;
    }

    private static bool IsUnchanged(ProjectImportedDocument document, ImportedDocumentInput input, string contentHash)
    {
        return document.ContentHash == contentHash
            && document.Title == input.Title
            && document.FrontmatterJson == input.FrontmatterJson
            && document.KnowledgeSourceId == input.KnowledgeSourceId
            && document.SourceUrl == input.SourceUrl
            && document.SourceVersion == input.SourceVersion;
    }

    private static async Task RemoveChunksAsync(BeaconContext context, int projectId, List<int> documentIds, CancellationToken cancellationToken)
    {
        if (documentIds.Count == 0)
        {
            return;
        }

        var staleChunks = await ImportedDocumentChunks.Of(context, projectId, documentIds)
            .ToListAsync(cancellationToken);

        if (staleChunks.Count == 0)
        {
            return;
        }

        var staleChunkIds = staleChunks
            .Select(x => x.Id)
            .ToList();

        var staleEmbeddings = await ImportedDocumentChunks.EmbeddingsOf(context, projectId, staleChunkIds)
            .ToListAsync(cancellationToken);

        context.McpDocChunks.RemoveRange(staleChunks);
        context.McpEmbeddings.RemoveRange(staleEmbeddings);
    }
}
