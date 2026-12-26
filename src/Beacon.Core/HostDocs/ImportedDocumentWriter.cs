using System.Security.Cryptography;
using System.Text;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Core.Services.Shared;
using Beacon.Core.Worker;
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

    /// <summary>
    /// Who a host document is for. Not read for a knowledge source's document, which follows its source. A host's own
    /// <see cref="IImportedDocumentWriter"/> has to store it, also on a document whose content did not change.
    /// </summary>
    public DocumentAudience HostAudience { get; init; }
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

    /// <summary>
    /// The documents this set archives also lose their title, content, front matter and link in the same save. For a delete
    /// someone asked for; without it an archived document keeps its text.
    /// </summary>
    internal bool WipeRemoved { get; init; }

    /// <summary>
    /// Runs in the write's own transaction once the knowledge source's row is taken, before anything is read or written: it
    /// throws to refuse a write its caller may no longer make (a key taken off the source, a source disabled meanwhile).
    /// Only for a set that belongs to a knowledge source.
    /// </summary>
    internal Func<BeaconContext, CancellationToken, Task>? Precondition { get; init; }

    /// <summary>What the source key may hold after this write; null sets no limit. Partial sets only.</summary>
    internal ImportedDocumentLimits? Limits { get; init; }

    /// <summary>
    /// A new or changed document whose chunks would pass this budget is left out of the write and counted
    /// (<see cref="ImportedDocumentWriteResult.LeftOutForChunks"/>): the other documents are written, and a document
    /// already stored under its path stays as it is. Null leaves nothing out. For a source that imports many documents at
    /// once; a set that refuses its one document states <see cref="Limits"/> instead.
    /// </summary>
    internal ImportedDocumentChunkBudget? LeaveOutOver { get; init; }

    /// <summary>
    /// Saves the context in place of its own <c>SaveChangesAsync</c>, given what the write changed, so the caller's security
    /// events commit with it; generated ids are set once it has saved. Not called when nothing changed. One set per write.
    /// A write without it records <see cref="SecurityAuditActions.DocumentsImported"/>.
    /// </summary>
    internal Func<BeaconContext, IReadOnlyList<ImportedDocumentChange>, CancellationToken, Task>? SaveAsync { get; init; }

    /// <summary>
    /// The set is the <c>ExposeDocs</c> synchronisation's own. Only such a set may use a source key
    /// <see cref="HostDocsSource.OwnsKey"/> names; any other is refused, since the next synchronisation would undo it.
    /// </summary>
    internal bool FromExposeDocs { get; init; }
}

/// <summary>
/// The most live documents and UTF-8 content bytes a source key may hold. A write that grows either past its limit is
/// refused; one that does not grow it is accepted, so a source over a limit that was lowered can still shrink.
/// <paramref name="MaxChunksPerDocument"/> bounds each document the write adds or rewrites, whose chunks are embedded one by
/// one: a small body of very short sentences makes many. <paramref name="MaxChunkCharactersPerDocument"/> bounds what those
/// chunks hold together: few chunks that overlap heavily can be large. Null sets no such limit.
/// </summary>
internal sealed record ImportedDocumentLimits(int MaxDocuments, long MaxBytes, int? MaxChunksPerDocument = null, long? MaxChunkCharactersPerDocument = null);

/// <summary>
/// The most chunks one document may make and the most characters those chunks may hold together, measured from its
/// sentences before a chunk is built.
/// </summary>
internal sealed record ImportedDocumentChunkBudget(int MaxChunks, long MaxCharacters)
{
    /// <summary>
    /// What a synced page or a host document may make: 20,000 chunks (about 80,000 sentences under the default chunk
    /// settings) holding 32 MiB of characters together. Ordinary documents stay far below both; a document passes them
    /// through very many short sentences, or a large body under a chunk overlap close to the window.
    /// </summary>
    public static readonly ImportedDocumentChunkBudget Synced = new(20_000, 32L * 1024 * 1024);

    public bool Holds(string content, int windowSentences, int overlapSentences)
    {
        var (count, characters) = DocumentChunker.Measure(content, windowSentences, overlapSentences);

        return count <= MaxChunks && characters <= MaxCharacters;
    }
}

internal enum ImportedDocumentOutcome
{
    Added,
    Updated,
    Archived
}

/// <summary>One document a write changes; its id is generated by the save when it is added.</summary>
internal sealed record ImportedDocumentChange(ProjectImportedDocument Document, ImportedDocumentOutcome Outcome);

/// <summary>Counts of one write: documents inserted, changed (content, name or audience) or restored, left alone, archived.</summary>
public sealed record ImportedDocumentWriteResult(int Added, int Updated, int Unchanged, int Removed, int ChunksWritten)
{
    /// <summary>
    /// The embedding re-index after the write did not complete (it failed, or the caller cancelled it after the save): the
    /// documents are saved and keyword-searchable, and the recurring re-index embeds them.
    /// </summary>
    public bool ReindexFailed { get; init; }

    /// <summary>
    /// The documents the write added or rewrote are saved and keyword-searchable, and not embedded yet: a background job
    /// follows, or, when <see cref="ReindexFailed"/> is set too, the recurring re-index.
    /// </summary>
    public bool IndexingPending { get; init; }

    /// <summary>
    /// A knowledge source the write was for is removed (archived), gone or of another project: nothing was written, and
    /// every count is zero.
    /// </summary>
    public bool KnowledgeSourceGone { get; init; }

    /// <summary>
    /// The new or changed documents left out because their chunks would be too many or too large together: not written,
    /// not counted in the other counts, a document already stored under the same path kept as it was.
    /// </summary>
    public int LeftOutForChunks { get; init; }

    /// <summary>
    /// The ids of the documents the write listed, changed or not. Not part of the result's equality: a caller outside
    /// Beacon cannot read it, and a list compares by reference.
    /// </summary>
    internal IReadOnlyList<int> DocumentIds { get; init; } = [];

    public bool Equals(ImportedDocumentWriteResult? other)
    {
        if (other is null)
        {
            return false;
        }

        return Added == other.Added
            && Updated == other.Updated
            && Unchanged == other.Unchanged
            && Removed == other.Removed
            && ChunksWritten == other.ChunksWritten
            && ReindexFailed == other.ReindexFailed
            && IndexingPending == other.IndexingPending
            && KnowledgeSourceGone == other.KnowledgeSourceGone
            && LeftOutForChunks == other.LeftOutForChunks;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Added, Updated, Unchanged, Removed, ChunksWritten, (ReindexFailed, IndexingPending), KnowledgeSourceGone, LeftOutForChunks);
    }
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
    /// has the new chunks embedded when anything changed, by a background job where the host runs one, else before it
    /// returns (the glossary and generated documentation are not re-indexed). A set touches only documents of the given
    /// project under its own source key; one under a key of <c>ExposeDocs</c> (<c>docs:dir:</c>, <c>docs:res:</c>) is
    /// refused. One unit of work: a single save for the whole call, with a security audit event of ids and counts, none
    /// when nothing changed.
    /// </summary>
    Task<ImportedDocumentWriteResult> WriteAsync(int projectId, IReadOnlyList<ImportedDocumentSet> sets, CancellationToken cancellationToken);
}

/// <summary>
/// Beacon's own writer, for the push, question-and-answer and upload handlers. A host may replace
/// <see cref="IImportedDocumentWriter"/>, but its writer cannot see what those handlers put on a set (the second access
/// check, the limits, the wipe on delete, the audit events) and would skip it silently. Internal, so it is never replaced.
/// </summary>
internal interface IKnowledgeDocumentWriter : IImportedDocumentWriter
{
    /// <summary>
    /// A write whose sets are known only inside its transaction: <paramref name="setsInTransaction"/> runs first in it, on
    /// the write's context, and may save there (a knowledge source the write's first document creates), so what it saved
    /// commits with the documents and is rolled back with them when the write is refused or fails. The sets are then
    /// written as <see cref="IImportedDocumentWriter.WriteAsync"/> writes them. It may run again when the write is retried.
    /// </summary>
    Task<ImportedDocumentWriteResult> WriteAsync(
        int projectId,
        Func<BeaconContext, CancellationToken, Task<IReadOnlyList<ImportedDocumentSet>>> setsInTransaction,
        CancellationToken cancellationToken);
}

/// <summary>
/// An unchanged document (same hash, title, frontmatter and source columns, same path casing, live) is not rewritten and
/// keeps its chunks; when only its host audience differs, that alone is saved. A new, changed, renamed-by-case or returning document is (re)written, its old chunks and their
/// embeddings dropped and its content chunked again; an archived document's chunks and embeddings are dropped. Archived
/// rows count as present, so a returning document un-archives its row instead of inserting a duplicate. Logs ids and
/// counts only, never content, titles or URLs (§1.11).
/// </summary>
internal sealed class ImportedDocumentWriter(
    IDbContextFactory<BeaconContext> contextFactory,
    IMcpSettingsProvider settingsProvider,
    ISecurityAuditRecorder securityAudit,
    ILogger<ImportedDocumentWriter> logger,
    IDocChunkIndexingService? docChunkIndexingService = null,
    IBeaconScheduler? scheduler = null) : IKnowledgeDocumentWriter
{
    /// <summary>How many documents stored without a canonical path one write fills; the source's row is held meanwhile.</summary>
    internal const int MaxCanonicalPathsPerWrite = 500;

    /// <summary>How many paths one lookup of stored documents names.</summary>
    internal const int PathsPerLookup = 500;

    public async Task<ImportedDocumentWriteResult> WriteAsync(
        int projectId,
        IReadOnlyList<ImportedDocumentSet> sets,
        CancellationToken cancellationToken)
    {
        Validate(sets);

        var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var written = KnowledgeSourceIdsOf(sets).Count == 0
            ? await WriteSetsAsync(context, projectId, sets, settings.DocChunkWindowSentences, settings.DocChunkOverlapSentences, cancellationToken)
            : await WriteInTransactionAsync(context, projectId, (_, _) => Task.FromResult(sets), settings, cancellationToken);

        return await ResultOfAsync(projectId, written, cancellationToken);
    }

    public async Task<ImportedDocumentWriteResult> WriteAsync(
        int projectId,
        Func<BeaconContext, CancellationToken, Task<IReadOnlyList<ImportedDocumentSet>>> setsInTransaction,
        CancellationToken cancellationToken)
    {
        var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var written = await WriteInTransactionAsync(
            context,
            projectId,
            async (x, token) =>
            {
                var sets = await setsInTransaction(x, token);
                Validate(sets);

                return sets;
            },
            settings,
            cancellationToken);

        return await ResultOfAsync(projectId, written, cancellationToken);
    }

    // A knowledge source's documents are written only while the source is live and of this project: its row is taken
    // first, in the write's own transaction, as a removal takes it. A removal that committed first leaves nothing to
    // write (null); one that comes later waits for this write and then wipes what it wrote. Leaving without a commit rolls
    // back what the sets' own preparation saved.
    private async Task<SetsWritten?> WriteInTransactionAsync(
        BeaconContext context,
        int projectId,
        Func<BeaconContext, CancellationToken, Task<IReadOnlyList<ImportedDocumentSet>>> setsInTransaction,
        McpSettingsData settings,
        CancellationToken cancellationToken)
    {
        SetsWritten? written = null;
        var strategy = context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            written = null;
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var sets = await setsInTransaction(context, cancellationToken);
            var knowledgeSourceIds = KnowledgeSourceIdsOf(sets);
            var taken = await KnowledgeSourceRemoval.TakeLiveAsync(context, knowledgeSourceIds, projectId, cancellationToken);
            if (taken != knowledgeSourceIds.Count)
            {
                return;
            }

            foreach (var set in sets)
            {
                if (set.Precondition != null)
                {
                    await set.Precondition(context, cancellationToken);
                }
            }

            written = await WriteSetsAsync(context, projectId, sets, settings.DocChunkWindowSentences, settings.DocChunkOverlapSentences, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        return written;
    }

    private async Task<ImportedDocumentWriteResult> ResultOfAsync(int projectId, SetsWritten? written, CancellationToken cancellationToken)
    {
        if (written?.LeftOutForChunks > 0)
        {
            logger.LogWarning(
                "{Count} imported documents of project {ProjectId} were left out: their search chunks would be too many or too large together.",
                written.LeftOutForChunks,
                projectId);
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
            return new ImportedDocumentWriteResult(0, 0, written.Unchanged, 0, 0)
            {
                DocumentIds = written.DocumentIds,
                LeftOutForChunks = written.LeftOutForChunks
            };
        }

        // Embeddings are an enrichment: the chunks are already searchable by keyword, a background job embeds them where the
        // host runs one, and the recurring doc-chunk re-index embeds anything neither did. Neither a failure nor a
        // cancellation fails the write that just committed (or host startup); the result says so.
        var indexing = await ImportedDocumentIndexing.AfterWriteAsync(contextFactory, docChunkIndexingService, scheduler, projectId, written.RewrittenIds, logger, cancellationToken);

        return new ImportedDocumentWriteResult(written.Added, written.Updated, written.Unchanged, written.Removed, written.ChunksWritten)
        {
            ReindexFailed = indexing.Failed,
            IndexingPending = indexing.Pending,
            DocumentIds = written.DocumentIds,
            LeftOutForChunks = written.LeftOutForChunks
        };
    }

    // The knowledge sources a write is for: the ones its documents name and the ones whose source key a set carries.
    private static List<int> KnowledgeSourceIdsOf(IReadOnlyList<ImportedDocumentSet> sets)
    {
        var ids = new HashSet<int>();
        foreach (var set in sets)
        {
            if (KnowledgeSourceKeys.KnowledgeSourceIdOf(set.SourceKey) is { } keyed)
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
    private async Task<SetsWritten> WriteSetsAsync(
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
        var stored = context.ProjectImportedDocuments
            .IgnoreQueryFilters()
            .Where(x => x.ProjectId == projectId)
            .Where(x => loweredSourceKeys.Contains(x.SourceKey.ToLower()));

        // Partial sets touch only the paths they name, so only those rows are read, found by their canonical path.
        // Whether a path is one of them is decided here, not in SQL: see ImportedDocumentPath.
        List<StoredDocument> rows = [];
        List<LiveDocuments> live = [];
        if (sets.All(x => x.Removal == ImportedDocumentRemoval.PartialSet))
        {
            if (sets.Any(x => x.Limits != null))
            {
                live = await LiveDocumentsQuery(stored).ToListAsync(cancellationToken);
            }

            var named = sets
                .SelectMany(x => x.Documents
                    .Select(y => y.Path)
                    .Concat(x.RemovePaths)
                    .Select(y => (x.SourceKey, Path: y)))
                .ToHashSet(DocumentKeyComparer.Instance);
            rows = await StoredDocumentsAsync(stored, named.Select(x => x.Path), cancellationToken);
            await FillCanonicalPathsAsync(context, rows, cancellationToken);

            var namedIds = rows
                .Where(x => named.Contains((x.SourceKey, x.Path)))
                .Select(x => x.Id)
                .ToList();
            stored = stored.Where(x => namedIds.Contains(x.Id));
        }

        var loaded = await stored.ToListAsync(cancellationToken);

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
        var listed = new List<ProjectImportedDocument>();
        var unchanged = 0;
        var reassigned = 0;
        var leftOut = 0;

        foreach (var set in sets)
        {
            foreach (var input in set.Documents)
            {
                var hostAudience = input.KnowledgeSourceId == null ? input.HostAudience : DocumentAudience.Project;
                var contentHash = input.ContentHash ?? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input.Content)));
                if (!existingByKey.TryGetValue((set.SourceKey, input.Path), out var document))
                {
                    if (set.LeaveOutOver?.Holds(input.Content, windowSentences, overlapSentences) == false)
                    {
                        leftOut++;
                        continue;
                    }

                    var created = new ProjectImportedDocument
                    {
                        ProjectId = projectId,
                        SourceKey = set.SourceKey,
                        Path = input.Path,
                        CanonicalPath = ImportedDocumentPath.Canonical(input.Path),
                        Title = input.Title,
                        ContentHash = contentHash,
                        Content = input.Content,
                        ContentBytes = Encoding.UTF8.GetByteCount(input.Content),
                        FrontmatterJson = input.FrontmatterJson,
                        ImportedTime = now,
                        KnowledgeSourceId = input.KnowledgeSourceId,
                        SourceUrl = input.SourceUrl,
                        SourceVersion = input.SourceVersion,
                        SourceModifiedTime = input.SourceModifiedTime,
                        HostAudience = hostAudience
                    };
                    added.Add(created);
                    listed.Add(created);
                    rechunk.Add(created);
                    continue;
                }

                matchedIds.Add(document.Id);
                listed.Add(document);
                var renamed = document.SourceKey != set.SourceKey || document.Path != input.Path;
                if (document.ArchivedTime == null && !renamed && IsUnchanged(document, input, contentHash))
                {
                    if (document.HostAudience == hostAudience)
                    {
                        unchanged++;
                        continue;
                    }

                    // Only whom it is for changed: its chunks and vectors stay, retrieval reads the audience from the row.
                    document.HostAudience = hostAudience;
                    reassigned++;
                    continue;
                }

                // Measured before a chunk is built. The stored document is matched, so a complete set does not archive it,
                // and keeps its text and chunks until a version that fits arrives.
                if (set.LeaveOutOver?.Holds(input.Content, windowSentences, overlapSentences) == false)
                {
                    leftOut++;
                    continue;
                }

                document.Unarchive();
                document.SourceKey = set.SourceKey;
                document.Path = input.Path;
                document.CanonicalPath = ImportedDocumentPath.Canonical(input.Path);
                document.Title = input.Title;
                document.ContentHash = contentHash;
                document.Content = input.Content;
                document.ContentBytes = Encoding.UTF8.GetByteCount(input.Content);
                document.FrontmatterJson = input.FrontmatterJson;
                document.ImportedTime = now;
                document.KnowledgeSourceId = input.KnowledgeSourceId;
                document.SourceUrl = input.SourceUrl;
                document.SourceVersion = input.SourceVersion;
                document.SourceModifiedTime = input.SourceModifiedTime;
                document.HostAudience = hostAudience;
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

        var wipedKeys = sets
            .Where(x => x.WipeRemoved)
            .Select(x => x.SourceKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var document in archived)
        {
            document.Archive();
            if (wipedKeys.Contains(document.SourceKey))
            {
                KnowledgeSourceRemoval.WipeText(document);
            }

            dropChunksFor.Add(document.Id);
        }

        if (added.Count == 0 && rechunk.Count == 0 && archived.Count == 0 && reassigned == 0)
        {
            return new SetsWritten(0, 0, unchanged, 0, 0) { DocumentIds = IdsOf(listed), LeftOutForChunks = leftOut };
        }

        foreach (var set in sets)
        {
            RequireWithinLimits(set, live, rows, added, rechunk, archived);
        }

        var chunks = new List<McpDocChunk>();
        foreach (var document in rechunk)
        {
            RequireWithinChunkLimits(sets, document, windowSentences, overlapSentences);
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

        await RemoveChunksAsync(context, projectId, dropChunksFor, cancellationToken);

        context.ProjectImportedDocuments.AddRange(added);
        context.McpDocChunks.AddRange(chunks);

        var written = new SetsWritten(added.Count, rechunk.Count - added.Count + reassigned, unchanged, archived.Count, chunks.Count)
        {
            LeftOutForChunks = leftOut
        };

        var saveAsync = sets
            .Select(x => x.SaveAsync)
            .Where(x => x != null)
            .FirstOrDefault();
        if (saveAsync == null)
        {
            await securityAudit.StageAsync(context, ImportedEvent(projectId, sets, written), cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
        }
        else
        {
            var isNew = added.ToHashSet();
            var changes = rechunk
                .Select(x => new ImportedDocumentChange(x, isNew.Contains(x) ? ImportedDocumentOutcome.Added : ImportedDocumentOutcome.Updated))
                .Concat(archived.Select(x => new ImportedDocumentChange(x, ImportedDocumentOutcome.Archived)))
                .ToList();
            await saveAsync(context, changes, cancellationToken);
        }

        return written with
        {
            DocumentIds = IdsOf(listed),
            RewrittenIds = IdsOf(rechunk)
        };
    }

    // Ids and counts only (§1.7): a source key is text a host chose, so the event does not carry it.
    private static SecurityAuditEntry ImportedEvent(int projectId, IReadOnlyList<ImportedDocumentSet> sets, SetsWritten written)
    {
        return new SecurityAuditEntry(SecurityAuditActions.DocumentsImported)
            .On(SecurityAuditResources.Project, projectId)
            .InProject(projectId)
            .With(new SecurityAuditDetails()
                .Add("fromExposeDocs", sets.Any(x => x.FromExposeDocs))
                .Add("knowledgeSourceIds", KnowledgeSourceIdsOf(sets))
                .Add("sets", sets.Count)
                .Add("added", written.Added)
                .Add("updated", written.Updated)
                .Add("unchanged", written.Unchanged)
                .Add("removed", written.Removed)
                .Add("overChunkLimit", written.LeftOutForChunks));
    }

    /// <summary>
    /// The live documents of <paramref name="stored"/> per source key, counted and measured in the database: what the archived
    /// ones number does not matter.
    /// </summary>
    internal static IQueryable<LiveDocuments> LiveDocumentsQuery(IQueryable<ProjectImportedDocument> stored)
    {
        return stored
            .Where(x => x.ArchivedTime == null)
            .GroupBy(x => x.SourceKey)
            .Select(x =>
                new LiveDocuments
                {
                    SourceKey = x.Key,
                    Count = x.Count(),
                    Bytes = x.Sum(y => (long)(y.ContentBytes ?? 0))
                });
    }

    /// <summary>The documents of <paramref name="stored"/> with one of these canonical paths, without their text.</summary>
    internal static IQueryable<StoredDocument> ByCanonicalPathQuery(IQueryable<ProjectImportedDocument> stored, IReadOnlyCollection<string> canonicalPaths)
    {
        // Not null first: PostgreSQL's translation would else also ask whether the list holds a null.
        return WithoutText(stored
            .Where(x => x.CanonicalPath != null)
            .Where(x => canonicalPaths.Contains(x.CanonicalPath)));
    }

    /// <summary>The documents of <paramref name="stored"/> without a canonical path, without their text.</summary>
    internal static IQueryable<StoredDocument> WithoutCanonicalPathQuery(IQueryable<ProjectImportedDocument> stored)
    {
        return WithoutText(stored.Where(x => x.CanonicalPath == null));
    }

    private static IQueryable<StoredDocument> WithoutText(IQueryable<ProjectImportedDocument> documents)
    {
        return documents
            .Select(x =>
                new StoredDocument
                {
                    Id = x.Id,
                    SourceKey = x.SourceKey,
                    Path = x.Path,
                    CanonicalPath = x.CanonicalPath,
                    ContentBytes = x.ContentBytes,
                    ArchivedTime = x.ArchivedTime
                });
    }

    // Every document that may have one of the paths: the ones with its canonical path, and the ones without any, which only
    // their own path can tell. In portions: SQL Server seeks the index for a list of parameters, but not for a longer list,
    // which it gets as one JSON value.
    private static async Task<List<StoredDocument>> StoredDocumentsAsync(
        IQueryable<ProjectImportedDocument> stored,
        IEnumerable<string> paths,
        CancellationToken cancellationToken)
    {
        var rows = await WithoutCanonicalPathQuery(stored).ToListAsync(cancellationToken);
        var portions = paths
            .Select(ImportedDocumentPath.Canonical)
            .Distinct(StringComparer.Ordinal)
            .Chunk(PathsPerLookup)
            .ToList();
        foreach (var portion in portions)
        {
            rows.AddRange(await ByCanonicalPathQuery(stored, portion).ToListAsync(cancellationToken));
        }

        // A collation that takes two of the paths for the same answers with a document in both their portions.
        return rows
            .DistinctBy(x => x.Id)
            .ToList();
    }

    // Documents stored before the canonical path was recorded: the migration filled the plain ASCII ones, the rest are filled
    // by the writes of their source, a bounded number each, so later ones no longer read them. A rolled back write leaves them
    // to the next.
    private static async Task FillCanonicalPathsAsync(BeaconContext context, List<StoredDocument> rows, CancellationToken cancellationToken)
    {
        var unfilled = rows
            .Where(x => x.CanonicalPath == null)
            .Take(MaxCanonicalPathsPerWrite)
            .ToList();
        foreach (var row in unfilled)
        {
            var canonicalPath = ImportedDocumentPath.Canonical(row.Path);
            await context.ProjectImportedDocuments
                .IgnoreQueryFilters()
                .Where(x => x.Id == row.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.CanonicalPath, canonicalPath), cancellationToken);
        }
    }

    // Judged on the rows as the source's locked row left them: a concurrent write of the same source waits for this one.
    private static void RequireWithinLimits(
        ImportedDocumentSet set,
        List<LiveDocuments> live,
        List<StoredDocument> rows,
        List<ProjectImportedDocument> added,
        List<ProjectImportedDocument> written,
        List<ProjectImportedDocument> archived)
    {
        if (set.Limits == null)
        {
            return;
        }

        var replaced = written
            .Concat(archived)
            .Except(added)
            .Select(x => x.Id)
            .ToHashSet();
        var writtenHere = written
            .Where(x => StringComparer.OrdinalIgnoreCase.Equals(x.SourceKey, set.SourceKey))
            .ToList();
        var replacedLive = rows
            .Where(x => x.ArchivedTime == null)
            .Where(x => StringComparer.OrdinalIgnoreCase.Equals(x.SourceKey, set.SourceKey))
            .Where(x => replaced.Contains(x.Id))
            .ToList();
        var liveBefore = live
            .Where(x => StringComparer.OrdinalIgnoreCase.Equals(x.SourceKey, set.SourceKey))
            .ToList();

        var documentsBefore = liveBefore.Sum(x => x.Count);
        var documents = documentsBefore - replacedLive.Count + writtenHere.Count;
        if (documents > set.Limits.MaxDocuments && documents > documentsBefore)
        {
            throw new BeaconValidationException($"This source already holds its {set.Limits.MaxDocuments} documents: delete one first, or ask the operator to raise the limit.", DocumentUploadCodes.SourceFull);
        }

        var bytesBefore = liveBefore.Sum(x => x.Bytes);
        var bytes = bytesBefore - replacedLive.Sum(x => (long)(x.ContentBytes ?? 0)) + writtenHere.Sum(x => (long)(x.ContentBytes ?? 0));
        if (bytes > set.Limits.MaxBytes && bytes > bytesBefore)
        {
            throw new BeaconValidationException($"This source would hold more than its {set.Limits.MaxBytes} bytes of content: delete a document first, or ask the operator to raise the limit.", DocumentUploadCodes.SourceFull);
        }
    }

    // Measured before a chunk is built: under a large overlap the chunks of one permitted document can take gigabytes, also
    // when they are few enough.
    private static void RequireWithinChunkLimits(
        IReadOnlyList<ImportedDocumentSet> sets,
        ProjectImportedDocument document,
        int windowSentences,
        int overlapSentences)
    {
        var limits = sets
            .Where(x => StringComparer.OrdinalIgnoreCase.Equals(x.SourceKey, document.SourceKey))
            .Select(x => x.Limits)
            .ToList();
        var maxCount = limits.Min(x => x?.MaxChunksPerDocument);
        var maxCharacters = limits.Min(x => x?.MaxChunkCharactersPerDocument);
        if (maxCount == null && maxCharacters == null)
        {
            return;
        }

        var (count, characters) = DocumentChunker.Measure(document.Content, windowSentences, overlapSentences);
        if (count > maxCount)
        {
            throw new BeaconValidationException($"The content makes more than the {maxCount} search chunks a document may have: split it into several documents, or ask the operator to raise the limit.", DocumentUploadCodes.TooManyChunks);
        }

        if (characters > maxCharacters)
        {
            throw new BeaconValidationException($"The content's search chunks hold more than the {maxCharacters} characters one document's may hold together: split it into several documents, or ask an administrator to lower the chunk overlap.", DocumentUploadCodes.ChunksTooLarge);
        }
    }

    private static List<int> IdsOf(List<ProjectImportedDocument> documents)
    {
        return documents
            .Select(x => x.Id)
            .ToList();
    }

    private static void Validate(IReadOnlyList<ImportedDocumentSet> sets)
    {
        // Messages name positions and limits only, never a key, path, title or URL (§1.11).
        var documentKeys = new HashSet<(string SourceKey, string Path)>(DocumentKeyComparer.Instance);
        if (sets.Count(x => x.SaveAsync != null) > 1)
        {
            throw new ArgumentException("Only one imported document set of a write may save it.", nameof(sets));
        }

        for (var i = 0; i < sets.Count; i++)
        {
            var set = sets[i];
            if (set.Limits != null && sets.Any(x => x.Removal != ImportedDocumentRemoval.PartialSet))
            {
                throw new ArgumentException($"Imported document set {i}: limits apply to partial sets only.", nameof(sets));
            }

            if (set.Precondition != null && KnowledgeSourceKeys.KnowledgeSourceIdOf(set.SourceKey) == null)
            {
                throw new ArgumentException($"Imported document set {i}: a precondition needs a knowledge source's source key.", nameof(sets));
            }

            if (!Enum.IsDefined(set.Removal))
            {
                throw new ArgumentException($"Imported document set {i}: choose a removal mode explicitly.", nameof(sets));
            }

            if (string.IsNullOrWhiteSpace(set.SourceKey) || set.SourceKey.Length > ProjectImportedDocument.MaxSourceKeyLength)
            {
                throw new ArgumentException($"Imported document set {i}: the source key must be 1 to {ProjectImportedDocument.MaxSourceKeyLength} characters.", nameof(sets));
            }

            if (!set.FromExposeDocs && HostDocsSource.OwnsKey(set.SourceKey))
            {
                throw new ArgumentException($"Imported document set {i}: source keys starting with '{HostDocsSource.DirectoryPrefix}' or '{HostDocsSource.ResourcePrefix}' belong to ExposeDocs; use a source key of your own.", nameof(sets));
            }

            var removePaths = set.RemovePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var j = 0; j < set.Documents.Count; j++)
            {
                var document = set.Documents[j];
                if (string.IsNullOrWhiteSpace(document.Path) || document.Path.Length > ProjectImportedDocument.MaxPathLength)
                {
                    throw new ArgumentException($"Imported document set {i}, document {j}: the path must be 1 to {ProjectImportedDocument.MaxPathLength} characters.", nameof(sets));
                }

                if (!Enum.IsDefined(document.HostAudience))
                {
                    throw new ArgumentException($"Imported document set {i}, document {j}: the audience is not one Beacon knows.", nameof(sets));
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

        public IReadOnlyList<int> DocumentIds { get; init; } = [];

        /// <summary>The documents added or rewritten: the ones whose chunks are new.</summary>
        public IReadOnlyList<int> RewrittenIds { get; init; } = [];

        public int LeftOutForChunks { get; init; }
    }

    /// <summary>The live documents of one source key as stored: how many, and their UTF-8 content bytes together.</summary>
    internal sealed class LiveDocuments
    {
        public string SourceKey { get; init; } = string.Empty;

        public int Count { get; init; }

        public long Bytes { get; init; }
    }

    /// <summary>A stored document without its text.</summary>
    internal sealed class StoredDocument
    {
        public int Id { get; init; }

        public string SourceKey { get; init; } = string.Empty;

        public string Path { get; init; } = string.Empty;

        public string? CanonicalPath { get; init; }

        public int? ContentBytes { get; init; }

        public DateTime? ArchivedTime { get; init; }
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
