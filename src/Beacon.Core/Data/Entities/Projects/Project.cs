using Beacon.Core.Data.Entities.Base;

namespace Beacon.Core.Data.Entities.Projects;

public class Project : ArchivableBaseEntity
{
    public required string Name { get; set; }
    public string? Description { get; set; }

    /// <summary>
    /// Set on the project a host declares (<c>ExposeDbContext</c>, <c>ExposeDocs</c>, <c>AddHostEndpointTools</c>):
    /// <c>host:{project name, lower-cased}</c>. Unique; null for projects created in Beacon.
    /// </summary>
    public string? HostManagedKey { get; set; }

    /// <summary>
    /// A restricted project: only its members (and Admins) reach it and the data sources it holds. False for an open
    /// project, which every reader reaches at their global role. <c>Beacon:Authorization:RequireProjectMembership</c>
    /// restricts every project whatever this says.
    /// </summary>
    public bool RequiresMembership { get; set; }

    /// <summary>
    /// When a background job that embeds this project's written documents was handed over, until it starts: writes
    /// meanwhile add no second job. Null while none waits (<c>ImportedDocumentIndexing</c>).
    /// </summary>
    public DateTime? DocumentIndexingQueuedTime { get; set; }

    public List<ProjectDataSource> DataSources { get; set; } = new();
    public List<GitHubRepository> Repositories { get; set; } = new();
    public List<ProjectDocumentation> Documentations { get; set; } = new();

    public List<ProjectMember> Members { get; set; } = new();
}
