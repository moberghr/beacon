using Microsoft.EntityFrameworkCore;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Core.Models;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>What the handlers of an upload source share: which source they may write to, and how a file is named in it.</summary>
internal static class UploadSource
{
    internal const string SourceNotFoundMessage = "Upload source not found.";

    internal const string DocumentNotFoundMessage = "Document not found.";

    internal const string DisabledMessage = "This upload source is disabled: enable it to change its documents.";

    internal const string FolderMessage = "The file name may not contain a folder.";

    /// <summary>The project of a live, enabled upload source: 404 without one, 409 while it is disabled.</summary>
    public static async Task<int> RequireWritableAsync(BeaconContext context, int knowledgeSourceId, CancellationToken cancellationToken)
    {
        return (await RequireLiveAsync(context, knowledgeSourceId, cancellationToken)).ProjectId;
    }

    /// <summary>As <see cref="RequireWritableAsync"/>, with whom the source's documents are for now.</summary>
    public static async Task<(int ProjectId, DocumentAudience Audience)> RequireLiveAsync(BeaconContext context, int knowledgeSourceId, CancellationToken cancellationToken)
    {
        var source = await context.ProjectKnowledgeSources
            .Where(x => x.Id == knowledgeSourceId)
            .Where(x => x.Type == KnowledgeSourceType.Upload)
            .Select(x =>
                new
                {
                    x.ProjectId,
                    x.Audience,
                    x.DisabledTime
                })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BeaconNotFoundException(SourceNotFoundMessage);
        if (source.DisabledTime != null)
        {
            throw new BeaconConflictException(DisabledMessage, DocumentUploadCodes.SourceUnavailable);
        }

        return (source.ProjectId, source.Audience);
    }

    /// <summary>
    /// Where a live document of the source is stored: 404 when the source has no such document, 409 while it is disabled.
    /// Read before the write, and again in its transaction.
    /// </summary>
    public static async Task<UploadedDocumentPath> RequireDocumentAsync(
        BeaconContext context,
        int knowledgeSourceId,
        int documentId,
        CancellationToken cancellationToken)
    {
        var projectId = await RequireWritableAsync(context, knowledgeSourceId, cancellationToken);

        var path = await context.ProjectImportedDocuments
            .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
            .Where(x => x.Id == documentId)
            .Select(x => x.Path)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BeaconNotFoundException(DocumentNotFoundMessage);

        return new UploadedDocumentPath(projectId, path);
    }

    /// <summary>
    /// Whether the source holds a live document with this file name, compared as the writer compares paths. SQL only narrows
    /// the read, by the canonical path; the names are matched here, since a collation may take different ones for the same.
    /// </summary>
    public static async Task<bool> HoldsAsync(BeaconContext context, int projectId, int knowledgeSourceId, string fileName, CancellationToken cancellationToken)
    {
        var canonicalPath = ImportedDocumentPath.Canonical(fileName);
        var paths = await context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
            .Where(x => x.CanonicalPath == null || x.CanonicalPath == canonicalPath)
            .Select(x => x.Path)
            .ToListAsync(cancellationToken);

        return paths.Contains(fileName, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The file's name as its document's path: the rules of a pushed path, and no folder.</summary>
    public static string FileName(string? fileName)
    {
        var path = PushSourceInput.Path(fileName);
        if (path.Contains('/'))
        {
            throw new BeaconValidationException(FolderMessage);
        }

        return path;
    }
}

/// <summary>A document's project and its path (the file's name) under its source.</summary>
internal sealed record UploadedDocumentPath(int ProjectId, string Path)
{
    public override string ToString() => $"{nameof(UploadedDocumentPath)} {{ ProjectId = {ProjectId}, Path = {RedactedPrint.Of(Path)} }}";
}
