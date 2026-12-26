using Beacon.Core.Data.Entities.Base;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.Data.Entities.Projects;

/// <summary>
/// A document the host ships with its deployment (markdown / text files or embedded resources declared through
/// <c>BeaconBuilder.ExposeDocs</c>), imported into a project at startup, or one of a knowledge source
/// (<see cref="KnowledgeSourceId"/>). Keyed by (ProjectId, SourceKey, Path); a
/// file that disappears from the host is archived, and an unchanged file (same <see cref="ContentHash"/>) is left
/// alone. Its chunks live in <see cref="McpDocChunk"/> with <c>ImportedDocumentId</c> set.
/// </summary>
public class ProjectImportedDocument : ArchivableBaseEntity
{
    public const int MaxSourceKeyLength = 300;
    public const int MaxPathLength = 400;
    public const int MaxSourceUrlLength = 1000;
    public const int MaxSourceVersionLength = 64;

    public int ProjectId { get; set; }

    /// <summary>The host registration the document came from, e.g. <c>docs:dir:docs/wiki</c>.</summary>
    public required string SourceKey { get; set; }

    /// <summary>Forward-slash path relative to the registered directory or resource prefix.</summary>
    public required string Path { get; set; }

    /// <summary>
    /// <see cref="Path"/> folded by <c>ImportedDocumentPath.Canonical</c>, which a write seeks its documents by. Set with every
    /// change of the path. Null for a document stored before it was recorded whose path is not plain ASCII, until a write of
    /// its source fills it.
    /// </summary>
    public string? CanonicalPath { get; set; }

    public required string Title { get; set; }

    /// <summary>SHA-256 (hex) of the raw file content, frontmatter included.</summary>
    public required string ContentHash { get; set; }

    /// <summary>Document body with the YAML frontmatter block removed.</summary>
    public required string Content { get; set; }

    /// <summary>
    /// The UTF-8 size of <see cref="Content"/>, so a source's size is read without its text; null for a document written
    /// before the size was recorded.
    /// </summary>
    public int? ContentBytes { get; set; }

    /// <summary>Frontmatter as a JSON object, or null when the document has none.</summary>
    public string? FrontmatterJson { get; set; }

    public DateTime ImportedTime { get; set; } = DateTime.UtcNow;

    /// <summary>The knowledge source the document was imported from; null for host-shipped documents.</summary>
    public int? KnowledgeSourceId { get; set; }

    /// <summary>Link to the page in the external system; null for host-shipped documents and when none was given.</summary>
    public string? SourceUrl { get; set; }

    /// <summary>Version of the page in the external system when it was imported.</summary>
    public string? SourceVersion { get; set; }

    /// <summary>When the page was last modified in the external system.</summary>
    public DateTime? SourceModifiedTime { get; set; }

    /// <summary>
    /// Who a host-shipped document is for. Read only while <see cref="KnowledgeSourceId"/> is null: a knowledge source's
    /// document follows <see cref="ProjectKnowledgeSource.Audience"/>.
    /// </summary>
    public DocumentAudience HostAudience { get; set; }

    public ProjectKnowledgeSource? KnowledgeSource { get; set; }

    public Project Project { get; set; } = null!;
}
