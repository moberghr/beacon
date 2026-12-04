using System.Linq.Expressions;
using System.Text.Json;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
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
    DateTime? SourceModifiedTime = null);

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
    DateTime? SourceModifiedTime = null);

/// <summary>
/// The one rule for which imported documents (and their chunks) are handed to a caller: a host document always, a knowledge
/// source's document only while its source is live and enabled. A disabled source's documents stay stored and come back
/// when it is enabled again; nothing is deleted. Every read that serves a document or a chunk applies it in its SQL, before
/// any paging or top-k, so a new read path cannot forget it.
/// </summary>
public static class ImportedDocumentServing
{
    // The source is read through the navigation: in SQL a LEFT JOIN that also carries the source's soft-delete filter, so an
    // archived (removed) source counts as absent; the archived check is written out for code that runs it in memory.
    private static readonly Expression<Func<ProjectImportedDocument, bool>> Served = x =>
        x.KnowledgeSourceId == null
        || (x.KnowledgeSource != null
            && x.KnowledgeSource.ArchivedTime == null
            && x.KnowledgeSource.DisabledTime == null);

    /// <summary>The documents a caller may be served: host documents, and those of a live, enabled knowledge source.</summary>
    public static IQueryable<ProjectImportedDocument> WhereServed(this IQueryable<ProjectImportedDocument> documents)
    {
        return documents.Where(Served);
    }

    /// <summary>
    /// The chunks a caller may be served: a generated documentation chunk (no imported document), or a chunk of a document
    /// <see cref="WhereServed(IQueryable{ProjectImportedDocument})"/> serves.
    /// </summary>
    public static IQueryable<McpDocChunk> WhereServed(this IQueryable<McpDocChunk> chunks)
    {
        var chunk = Expression.Parameter(typeof(McpDocChunk), "x");
        var document = Expression.Property(chunk, nameof(McpDocChunk.ImportedDocument));
        var served = Expression.OrElse(
            Expression.Equal(Expression.Property(chunk, nameof(McpDocChunk.ImportedDocumentId)), Expression.Constant(null, typeof(int?))),
            Expression.AndAlso(
                Expression.NotEqual(document, Expression.Constant(null, typeof(ProjectImportedDocument))),
                ReplacingExpressionVisitor.Replace(Served.Parameters[0], document, Served.Body)));

        return chunks.Where(Expression.Lambda<Func<McpDocChunk, bool>>(served, chunk));
    }
}

/// <summary>
/// Read shapes over <c>ProjectImportedDocument</c>, shared by the REST handlers and the MCP <c>get_documentation</c>
/// tool. Every query hard-filters on the caller's project (§1.12), serves only what
/// <see cref="ImportedDocumentServing.WhereServed(IQueryable{ProjectImportedDocument})"/> serves (no document of a disabled
/// or removed knowledge source) and — through the global soft-delete filter — skips archived documents.
/// </summary>
public static class ImportedDocumentQueries
{
    public static IQueryable<ImportedDocumentSummary> ListForProject(BeaconContext context, int projectId)
    {
        return context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .WhereServed()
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

    public static IQueryable<ImportedDocumentContent> ById(BeaconContext context, int projectId, int documentId)
    {
        return context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Id == documentId)
            .WhereServed()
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
    /// Documents whose path or title equals <paramref name="pathOrTitle"/> (case-insensitive), path matches first.
    /// </summary>
    public static IQueryable<ImportedDocumentContent> ByPathOrTitle(BeaconContext context, int projectId, string pathOrTitle)
    {
        var lower = pathOrTitle.Trim().ToLowerInvariant();

        return context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Path.ToLower() == lower || x.Title.ToLower() == lower)
            .WhereServed()
            .OrderBy(x => x.Path.ToLower() == lower ? 0 : 1)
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
