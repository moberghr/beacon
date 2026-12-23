using Beacon.Core.Data.Entities.Base;

namespace Beacon.Core.Data.Entities.Projects;

/// <summary>
/// An API key that may write to a push knowledge source. A key without a row here is refused whatever its scope or
/// project rights.
/// </summary>
public class ProjectKnowledgeSourceApiKey : BaseEntity
{
    public int KnowledgeSourceId { get; set; }

    /// <summary><c>ApiKeyCredentials.Id</c>; never the key or its hash.</summary>
    public int ApiKeyId { get; set; }

    public ProjectKnowledgeSource KnowledgeSource { get; set; } = null!;

    public ApiKeyCredential ApiKey { get; set; } = null!;
}
