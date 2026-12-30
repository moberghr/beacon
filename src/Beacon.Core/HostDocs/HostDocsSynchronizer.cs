using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostData;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Beacon.Core.HostDocs;

/// <summary>Result of syncing the imported documents of one project.</summary>
internal sealed record HostDocsSyncOutcome(
    int ProjectId,
    int Added,
    int Updated,
    int Archived,
    int Unchanged,
    int Skipped,
    int ChunksWritten);

/// <summary>
/// Upserts every <c>ExposeDocs</c> document into <see cref="ProjectImportedDocument"/>, keyed by
/// (ProjectId, SourceKey, Path), through <see cref="IImportedDocumentWriter"/>. An unchanged file (same content hash) is
/// left alone; a file that disappeared is archived; a new or changed file is re-chunked into <see cref="McpDocChunk"/>
/// so the keyword arm of <c>search</c> finds it with no embedder. When embeddings are available the project's doc-chunk
/// re-index then embeds the new chunks. The project comes from <see cref="IHostProjectResolver"/> (by
/// <c>Project.HostManagedKey</c>, never by name). Every registered source is written as a complete set, and so is every
/// <c>ExposeDocs</c> source no longer registered (empty, so its documents are archived), all in one write; documents of a
/// knowledge source, and those host code wrote under a source key of its own, are never touched. (SourceKey, Path) is matched case-insensitively, as SQL Server's unique index compares it:
/// a file renamed only by case updates its row, and two files whose paths differ only by case keep the first and skip
/// the other with a warning. A project without a registration is not visited, so its host documents stay as they are; a
/// Warning counts those that callers outside the project may read. Called by the host at startup through <c>SyncBeaconHostAsync</c> — deliberately not a
/// hosted service (§2.15).
/// </summary>
internal sealed class HostDocsSynchronizer(
    IDbContextFactory<BeaconContext> contextFactory,
    IHostProjectResolver projectResolver,
    IEnumerable<HostDocsRegistration> registrations,
    IImportedDocumentWriter documentWriter,
    string contentRoot,
    ILogger<HostDocsSynchronizer> logger)
{
    internal static readonly EventId OpenDocumentsLeftEvent = new(9134, "HostDocsOpenDocumentsLeft");

    // How many project ids the Warning names; it always carries the full counts.
    private const int MaxLoggedProjects = 20;

    public async Task<IReadOnlyList<HostDocsSyncOutcome>> SyncAllAsync(CancellationToken cancellationToken)
    {
        var outcomes = new List<HostDocsSyncOutcome>();
        var byProject = registrations
            .GroupBy(x => x.ProjectName, StringComparer.Ordinal)
            .ToList();

        foreach (var project in byProject)
        {
            outcomes.Add(await SyncProjectAsync(project.Key, project.ToList(), cancellationToken));
        }

        await WarnAboutOpenDocumentsLeftAsync(outcomes.Select(x => x.ProjectId).ToList(), cancellationToken);

        return outcomes;
    }

    public async Task<HostDocsSyncOutcome> SyncProjectAsync(
        string projectName,
        IReadOnlyList<HostDocsRegistration> projectRegistrations,
        CancellationToken cancellationToken)
    {
        // Every registered source gets a set, also one that found no files, so its removed files are archived.
        var documentsByKey = projectRegistrations
            .SelectMany(x => x.Sources)
            .Select(x => x.Key)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(x => x, _ => new List<ImportedDocumentInput>(), StringComparer.Ordinal);

        var desiredKeys = new HashSet<(string SourceKey, string Path)>(DocumentKeyComparer.Instance);
        var skipped = 0;

        // A file two registrations find (the same folder spelled in another case) is imported once, for the first: the one
        // whose documents fewer callers may read goes first.
        var restrictedFirst = projectRegistrations
            .OrderByDescending(x => DocumentAudienceScope.Of(x.Options.Audience).Served.Count)
            .ToList();
        foreach (var registration in restrictedFirst)
        {
            var discovery = HostDocsDiscovery.Discover(registration, contentRoot);
            foreach (var skip in discovery.Skipped)
            {
                // Relative path and reason only — never the content (§1.11).
                logger.LogWarning("ExposeDocs skipped {Path} from {SourceKey}: {Reason}.", skip.Path, skip.SourceKey, skip.Reason);
            }

            skipped += discovery.Skipped.Count;
            foreach (var document in discovery.Documents)
            {
                if (!desiredKeys.Add((document.SourceKey, document.Path)))
                {
                    // Path only (§1.11). The unique index is case-insensitive on SQL Server, so both cannot be stored.
                    logger.LogWarning("ExposeDocs skipped {Path} from {SourceKey}: another file differs from it only by letter case.", document.Path, document.SourceKey);
                    skipped++;
                    continue;
                }

                var parsed = HostDocumentParser.Parse(document.Path, document.RawContent);
                documentsByKey[document.SourceKey].Add(new ImportedDocumentInput(document.Path, parsed.Title, parsed.Body, parsed.FrontmatterJson)
                {
                    ContentHash = document.ContentHash,
                    HostAudience = registration.Options.Audience
                });
            }
        }

        var projectId = await projectResolver.EnsureAsync(projectName, null, cancellationToken);

        var sets = documentsByKey
            .Select(x =>
                new ImportedDocumentSet(x.Key, x.Value, ImportedDocumentRemoval.CompleteSet)
                {
                    LeaveOutOver = ImportedDocumentChunkBudget.Synced,
                    FromExposeDocs = true
                })
            .ToList();

        // An ExposeDocs source that is no longer registered is written as an empty complete set, so its documents are
        // archived. A key host code chose for its own imports is not one of them, nor is a knowledge source's.
        var storedSourceKeys = await ReadStoredHostSourceKeysAsync(projectId, cancellationToken);
        var registeredSourceKeys = documentsByKey.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unregisteredSourceKeys = storedSourceKeys
            .Where(HostDocsSource.OwnsKey)
            .Where(x => !registeredSourceKeys.Contains(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var sourceKey in unregisteredSourceKeys)
        {
            sets.Add(new ImportedDocumentSet(sourceKey, [], ImportedDocumentRemoval.CompleteSet) { FromExposeDocs = true });
        }

        var result = await documentWriter.WriteAsync(projectId, sets, cancellationToken);

        // A document whose chunks would be too many or too large together is skipped like an unreadable file: the others
        // are imported, and the writer logged the count.
        skipped += result.LeftOutForChunks;

        if (result.Added == 0 && result.Updated == 0 && result.Removed == 0)
        {
            logger.LogInformation(
                "Host docs for project {ProjectId} unchanged: {Unchanged} documents, {Skipped} skipped.",
                projectId,
                result.Unchanged,
                skipped);

            return new HostDocsSyncOutcome(projectId, 0, 0, 0, result.Unchanged, skipped, 0);
        }

        logger.LogInformation(
            "Host docs for project {ProjectId} synced: {Added} added, {Updated} updated, {Archived} archived, {Unchanged} unchanged, {Skipped} skipped, {Chunks} chunks written.",
            projectId,
            result.Added,
            result.Updated,
            result.Removed,
            result.Unchanged,
            skipped,
            result.ChunksWritten);

        return new HostDocsSyncOutcome(projectId, result.Added, result.Updated, result.Removed, result.Unchanged, skipped, result.ChunksWritten);
    }

    /// <summary>
    /// Per project outside <paramref name="syncedProjectIds"/>, how many live host documents callers outside the project may
    /// read. An archived project serves nothing and is left out.
    /// </summary>
    internal static IQueryable<OpenHostDocuments> OpenDocumentsOutside(BeaconContext context, IReadOnlyCollection<int> syncedProjectIds)
    {
        return context.ProjectImportedDocuments
            .Where(x => x.KnowledgeSourceId == null)
            .Where(x => x.HostAudience != DocumentAudience.Project)
            .Where(x => !syncedProjectIds.Contains(x.ProjectId))
            .Where(x => x.Project.ArchivedTime == null)
            .GroupBy(x => x.ProjectId)
            .Select(x =>
                new OpenHostDocuments
                {
                    ProjectId = x.Key,
                    Documents = x.Count()
                })
            .OrderBy(x => x.ProjectId);
    }

    private async Task WarnAboutOpenDocumentsLeftAsync(IReadOnlyCollection<int> syncedProjectIds, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var left = await OpenDocumentsOutside(context, syncedProjectIds).ToListAsync(cancellationToken);
        if (left.Count == 0)
        {
            return;
        }

        logger.LogWarning(
            OpenDocumentsLeftEvent,
            "{Documents} host documents in {Projects} projects without an ExposeDocs registration in this host are still served to callers outside their project (SignedIn or Public). Project ids, at most {MaxProjects}: {ProjectIds}.",
            left.Sum(x => x.Documents),
            left.Count,
            MaxLoggedProjects,
            string.Join(", ", left.Take(MaxLoggedProjects).Select(x => x.ProjectId)));
    }

    private async Task<List<string>> ReadStoredHostSourceKeysAsync(int projectId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.KnowledgeSourceId == null)
            .Select(x => x.SourceKey)
            .Distinct()
            .ToListAsync(cancellationToken);
    }
}

/// <summary>How many of a project's host documents callers outside the project may read.</summary>
internal sealed record OpenHostDocuments
{
    public required int ProjectId { get; init; }

    public required int Documents { get; init; }
}

/// <summary>(SourceKey, Path) compared ignoring case — the comparison SQL Server's unique index applies.</summary>
internal sealed class DocumentKeyComparer : IEqualityComparer<(string SourceKey, string Path)>
{
    public static readonly DocumentKeyComparer Instance = new();

    public bool Equals((string SourceKey, string Path) x, (string SourceKey, string Path) y) =>
        StringComparer.OrdinalIgnoreCase.Equals(x.SourceKey, y.SourceKey)
        && StringComparer.OrdinalIgnoreCase.Equals(x.Path, y.Path);

    public int GetHashCode((string SourceKey, string Path) obj) =>
        HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.SourceKey),
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path));
}
