using Beacon.Core.Data.Entities.Base;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.Data.Entities.Projects;

/// <summary>
/// An external documentation site (Confluence) whose pages are imported into a project as
/// <see cref="ProjectImportedDocument"/> rows. Not a data source: it runs no SQL and has no connection resolver path.
/// </summary>
public class ProjectKnowledgeSource : ArchivableBaseEntity
{
    public const int MaxNameLength = 200;
    public const int MaxBaseUrlLength = 500;
    public const int MaxSpaceKeysLength = 500;
    public const int MaxLabelFilterLength = 200;
    public const int MaxRootPageIdLength = 64;

    public int ProjectId { get; set; }

    public KnowledgeSourceType Type { get; set; }

    public required string Name { get; set; }

    public required string BaseUrl { get; set; }

    /// <summary>Comma-separated Confluence space keys to import.</summary>
    public required string SpaceKeys { get; set; }

    public string? LabelFilter { get; set; }

    public string? RootPageId { get; set; }

    /// <summary>Encrypted (<c>IEncryptionService</c>) JSON of the account e-mail and API token. Never returned or logged.</summary>
    public required string EncryptedCredentials { get; set; }

    public DateTime? LastSyncedTime { get; set; }

    /// <summary>When the last complete listing pass (which archives pages that are gone) finished.</summary>
    public DateTime? LastFullPassTime { get; set; }

    public DateTime? DisabledTime { get; set; }

    /// <summary><c>Users.ExternalId</c> of the creator; scheduled syncs run as this user.</summary>
    public string? CreatedByUserId { get; set; }

    public Project Project { get; set; } = null!;
}
