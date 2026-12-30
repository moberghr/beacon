using Beacon.Core.Data.Entities.Base;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.Data.Entities.Projects;

/// <summary>
/// Where documents of a project come from, stored as <see cref="ProjectImportedDocument"/> rows: an external
/// documentation site (Confluence) or public website whose pages are imported, or an external system that pushes documents with an API key
/// the source names (<see cref="ApiKeys"/>). Not a data source: it runs no SQL and has no connection resolver path.
/// </summary>
public class ProjectKnowledgeSource : ArchivableBaseEntity
{
    public const int MaxNameLength = 200;
    public const int MaxBaseUrlLength = 500;
    public const int MaxSpaceKeysLength = 500;
    public const int MaxLabelFilterLength = 200;
    public const int MaxRootPageIdLength = 64;
    public const int MaxPushKeyLength = 100;

    public int ProjectId { get; set; }

    public KnowledgeSourceType Type { get; set; }

    public required string Name { get; set; }

    /// <summary>The Confluence site, or a website's start address or sitemap; null for other types.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>How a website's pages are found; null for other types.</summary>
    public WebsiteReadMode? WebsiteMode { get; set; }

    /// <summary>Comma-separated Confluence space keys to import; null for a push source.</summary>
    public string? SpaceKeys { get; set; }

    public string? LabelFilter { get; set; }

    public string? RootPageId { get; set; }

    /// <summary>Encrypted (<c>IEncryptionService</c>) JSON of the account e-mail and API token. Never returned or logged. Null for other types than Confluence.</summary>
    public string? EncryptedCredentials { get; set; }

    /// <summary>
    /// The key that names a push source in the push API's routes, unique among the project's live sources; null for other
    /// types. Lower case; never changed after the source is created.
    /// </summary>
    public string? PushKey { get; set; }

    /// <summary>Who the source's documents are for; read by every retrieval, so a change applies to the next call.</summary>
    public DocumentAudience Audience { get; set; }

    public DateTime? LastSyncedTime { get; set; }

    /// <summary>When the last complete listing pass (which archives pages that are gone) finished.</summary>
    public DateTime? LastFullPassTime { get; set; }

    public DateTime? DisabledTime { get; set; }

    /// <summary><c>Users.ExternalId</c> of the creator; scheduled syncs run as this user.</summary>
    public string? CreatedByUserId { get; set; }

    public Project Project { get; set; } = null!;

    /// <summary>The API keys that may write to a push source.</summary>
    public List<ProjectKnowledgeSourceApiKey> ApiKeys { get; set; } = [];
}
