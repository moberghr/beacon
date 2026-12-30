using System.Linq.Expressions;
using System.Text.Json;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Microsoft.EntityFrameworkCore.Query;

namespace Beacon.Core.HostDocs;

/// <summary>
/// An imported document without its content. The knowledge source columns are null for a host-shipped document; for a
/// knowledge source's document they name the source, the page's link (as stored — render it through
/// <see cref="ImportedDocumentSource.LinkOf"/>), its version and when it was last modified there.
/// </summary>
public sealed record ImportedDocumentSummary(
    int Id,
    string SourceKey,
    string Path,
    string Title,
    DateTime ImportedTime,
    int? KnowledgeSourceId = null,
    string? SourceUrl = null,
    string? SourceVersion = null,
    DateTime? SourceModifiedTime = null)
{
    /// <summary>Whether search finds the document by meaning yet; null where the read did not ask.</summary>
    public DocumentIndexingState? Indexing { get; init; }
}

/// <summary>An imported document with its content; the knowledge source columns as in <see cref="ImportedDocumentSummary"/>.</summary>
public sealed record ImportedDocumentContent(
    int Id,
    string SourceKey,
    string Path,
    string Title,
    string Content,
    string? FrontmatterJson,
    DateTime ImportedTime,
    int? KnowledgeSourceId = null,
    string? SourceUrl = null,
    string? SourceVersion = null,
    DateTime? SourceModifiedTime = null)
{
    /// <summary>Whether search finds the document by meaning yet; null where the read did not ask.</summary>
    public DocumentIndexingState? Indexing { get; init; }
}

/// <summary>
/// The one rule for which imported documents (and their chunks) are handed to a caller: a host document always, a knowledge
/// source's document only while its source is live and enabled. A disabled source's documents stay stored and come back
/// when it is enabled again; nothing is deleted. Either only while its audience (the source's, or a host document's own) is one
/// the call serves (<see cref="DocumentAudienceScope"/>). Every read that serves a document or a chunk applies it in its SQL,
/// before any paging or top-k, and has to state its audience, so a new read path cannot forget it.
/// </summary>
public static class ImportedDocumentServing
{
    /// <summary>
    /// The documents a call serving <paramref name="audience"/> may return: host documents, and those of a live, enabled
    /// knowledge source, whose audience the call serves.
    /// </summary>
    public static IQueryable<ProjectImportedDocument> WhereServed(this IQueryable<ProjectImportedDocument> documents, DocumentAudienceScope audience)
    {
        return documents.Where(ServedTo(audience));
    }

    /// <summary>
    /// The chunks a call serving <paramref name="audience"/> may return: a chunk of a document
    /// <see cref="WhereServed(IQueryable{ProjectImportedDocument}, DocumentAudienceScope)"/> serves, and, unless the call
    /// serves documents only, a generated documentation chunk (no imported document). A chunk that names a documentation
    /// section and an imported document is no valid chunk (Beacon writes none): its origin is not known, so no call gets it.
    /// </summary>
    public static IQueryable<McpDocChunk> WhereServed(this IQueryable<McpDocChunk> chunks, DocumentAudienceScope audience)
    {
        var documentServed = ServedTo(audience);
        var chunk = Expression.Parameter(typeof(McpDocChunk), "x");
        var document = Expression.Property(chunk, nameof(McpDocChunk.ImportedDocument));
        Expression served = Expression.AndAlso(
            Expression.NotEqual(document, Expression.Constant(null, typeof(ProjectImportedDocument))),
            Expression.AndAlso(
                Expression.Equal(Expression.Property(chunk, nameof(McpDocChunk.SourceSectionId)), Expression.Constant(0)),
                ReplacingExpressionVisitor.Replace(documentServed.Parameters[0], document, documentServed.Body)));

        if (!audience.DocumentsOnly)
        {
            served = Expression.OrElse(
                Expression.Equal(Expression.Property(chunk, nameof(McpDocChunk.ImportedDocumentId)), Expression.Constant(null, typeof(int?))),
                served);
        }

        return chunks.Where(Expression.Lambda<Func<McpDocChunk, bool>>(served, chunk));
    }

    // The source is read through the navigation: in SQL a LEFT JOIN that also carries the source's soft-delete filter, so an
    // archived (removed) source counts as absent; the archived check is written out for code that runs it in memory. The
    // served audiences are a captured local, so they reach the SQL as parameters.
    private static Expression<Func<ProjectImportedDocument, bool>> ServedTo(DocumentAudienceScope audience)
    {
        ArgumentNullException.ThrowIfNull(audience);
        var audiences = audience.Served.ToList();

        return x =>
            (x.KnowledgeSourceId == null && audiences.Contains(x.HostAudience))
            || (x.KnowledgeSource != null
                && x.KnowledgeSource.ArchivedTime == null
                && x.KnowledgeSource.DisabledTime == null
                && audiences.Contains(x.KnowledgeSource.Audience));
    }
}

/// <summary>
/// Read shapes over <c>ProjectImportedDocument</c>, shared by the REST handlers and the MCP <c>get_documentation</c>
/// tool. Every query hard-filters on the caller's project (§1.12), serves only what
/// <see cref="ImportedDocumentServing.WhereServed(IQueryable{ProjectImportedDocument}, DocumentAudienceScope)"/> serves (no
/// document of a disabled or removed knowledge source, none for an audience the call does not serve) and — through the global soft-delete filter — skips archived documents.
/// </summary>
public static class ImportedDocumentQueries
{
    public static IQueryable<ImportedDocumentSummary> ListForProject(BeaconContext context, int projectId, DocumentAudienceScope audience)
    {
        return context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .WhereServed(audience)
            .OrderBy(x => x.Path)
            .ThenBy(x => x.Id)
            .Select(x =>
                new ImportedDocumentSummary(
                    x.Id,
                    x.SourceKey,
                    x.Path,
                    x.Title,
                    x.ImportedTime,
                    x.KnowledgeSourceId,
                    x.SourceUrl,
                    x.SourceVersion,
                    x.SourceModifiedTime));
    }

    public static IQueryable<ImportedDocumentContent> ById(BeaconContext context, int projectId, int documentId, DocumentAudienceScope audience)
    {
        return context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Id == documentId)
            .WhereServed(audience)
            .Select(x =>
                new ImportedDocumentContent(
                    x.Id,
                    x.SourceKey,
                    x.Path,
                    x.Title,
                    x.Content,
                    x.FrontmatterJson,
                    x.ImportedTime,
                    x.KnowledgeSourceId,
                    x.SourceUrl,
                    x.SourceVersion,
                    x.SourceModifiedTime));
    }

    /// <summary>
    /// Documents whose name (<see cref="ImportedDocumentName"/>), path or title is <paramref name="pathOrTitle"/>: exactly,
    /// or ignoring case as the database folds it (<see cref="StoredText.Lower"/> on both sides, so a database that folds
    /// ASCII letters only still finds the exact text). The exact name first, then a name that differs in case, then paths
    /// the same way, then titles. A path is unique only within its source, so several documents can share it.
    /// </summary>
    public static IQueryable<ImportedDocumentContent> ByPathOrTitle(BeaconContext context, int projectId, string pathOrTitle, DocumentAudienceScope audience)
    {
        // Two locals, so the exact comparison and the folded one each get their own parameter.
        var exact = pathOrTitle.Trim();
        var folded = exact;

        // Text that is no name compares with an empty source key, which no document has.
        var (sourceKey, namedPath) = ImportedDocumentName.Parse(exact) ?? (string.Empty, string.Empty);
        var foldedSourceKey = sourceKey;
        var foldedNamedPath = namedPath;

        return context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => (x.SourceKey == sourceKey && x.Path == namedPath)
                || (StoredText.Lower(x.SourceKey) == StoredText.Lower(foldedSourceKey) && StoredText.Lower(x.Path) == StoredText.Lower(foldedNamedPath))
                || x.Path == exact
                || x.Title == exact
                || StoredText.Lower(x.Path) == StoredText.Lower(folded)
                || StoredText.Lower(x.Title) == StoredText.Lower(folded))
            .WhereServed(audience)
            .OrderBy(x => x.SourceKey == sourceKey && x.Path == namedPath ? 0
                : StoredText.Lower(x.SourceKey) == StoredText.Lower(foldedSourceKey) && StoredText.Lower(x.Path) == StoredText.Lower(foldedNamedPath) ? 1
                : x.Path == exact ? 2
                : StoredText.Lower(x.Path) == StoredText.Lower(folded) ? 3
                : 4)
            .ThenBy(x => x.Path)
            .ThenBy(x => x.Id)
            .Select(x =>
                new ImportedDocumentContent(
                    x.Id,
                    x.SourceKey,
                    x.Path,
                    x.Title,
                    x.Content,
                    x.FrontmatterJson,
                    x.ImportedTime,
                    x.KnowledgeSourceId,
                    x.SourceUrl,
                    x.SourceVersion,
                    x.SourceModifiedTime));
    }
}

/// <summary>
/// The link to the page an imported document came from (a knowledge source's page). It is text an external system
/// supplied: only an absolute <c>https</c> URL of printable ASCII without the characters a URL must escape (spaces,
/// quotes, angle brackets, backticks, braces, pipes, carets, backslashes) is rendered; anything else is left out, so a
/// rendered link never carries a line break, a hidden character or a block marker.
/// </summary>
public static class ImportedDocumentSource
{
    /// <summary><paramref name="sourceUrl"/> when it is such a link, else null.</summary>
    public static string? LinkOf(string? sourceUrl)
    {
        if (string.IsNullOrEmpty(sourceUrl) || !sourceUrl.All(IsLinkCharacter))
        {
            return null;
        }

        return Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host.Length > 0
                ? sourceUrl
                : null;
    }

    private static bool IsLinkCharacter(char character)
    {
        return character is > ' ' and < '\u007F'
            && character is not ('"' or '<' or '>' or '`' or '{' or '}' or '|' or '^' or '\\');
    }
}

/// <summary>
/// Where a knowledge source's page sits: its space key and the ancestor titles from the space root down to its parent,
/// read from the frontmatter the sync stores (<c>{"spaceKey":"ENG","breadcrumb":["Home","Payments"],"labels":[…]}</c>,
/// written by <c>KnowledgeSourceFrontmatter</c>). Both are text from the external system.
/// </summary>
internal sealed record KnowledgeSourcePagePlace(string? SpaceKey, IReadOnlyList<string> Breadcrumb)
{
    public static KnowledgeSourcePagePlace None { get; } = new(null, []);

    /// <summary>
    /// The place <paramref name="frontmatterJson"/> holds: <see cref="None"/> when it is empty, a missing or non-string
    /// value left out; null when it is not a JSON object, so the caller can say the frontmatter was unreadable.
    /// </summary>
    public static KnowledgeSourcePagePlace? Read(string? frontmatterJson)
    {
        if (string.IsNullOrWhiteSpace(frontmatterJson))
        {
            return None;
        }

        try
        {
            using var document = JsonDocument.Parse(frontmatterJson);

            return PlaceOf(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static KnowledgeSourcePagePlace? PlaceOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var spaceKey = root.TryGetProperty(KnowledgeSourceFrontmatter.SpaceKeyProperty, out var space) && space.ValueKind == JsonValueKind.String
            ? space.GetString()
            : null;

        var breadcrumb = new List<string>();
        if (root.TryGetProperty(KnowledgeSourceFrontmatter.BreadcrumbProperty, out var ancestors) && ancestors.ValueKind == JsonValueKind.Array)
        {
            foreach (var ancestor in ancestors.EnumerateArray())
            {
                if (ancestor.ValueKind == JsonValueKind.String)
                {
                    breadcrumb.Add(ancestor.GetString()!);
                }
            }
        }

        return new KnowledgeSourcePagePlace(spaceKey, breadcrumb);
    }
}
