namespace Beacon.Core.HostEndpoints;

/// <summary>One host endpoint tool as the project brief lists it.</summary>
/// <param name="Name">The declared name (what <c>call_api</c> takes).</param>
/// <param name="ToolName">The MCP tool name (<c>api_&lt;name&gt;</c>).</param>
/// <param name="Description">The first line of the tool description.</param>
public sealed record HostEndpointToolSummary(string Name, string ToolName, string Description)
{
    /// <summary>False for a write tool (exposed only with <c>AllowWriteTools</c>). Default true.</summary>
    public bool ReadOnly { get; init; } = true;

    /// <summary>The tool's arguments on one line (<c>id (required), include</c>); empty when it takes none.</summary>
    public string Arguments { get; init; } = string.Empty;
}

/// <summary>The host endpoint tools of one project.</summary>
/// <param name="CatalogMode">True when the tools are reached through <c>search_api</c> / <c>call_api</c> rather than by name.</param>
public sealed record HostEndpointToolListing(IReadOnlyList<HostEndpointToolSummary> Tools, bool CatalogMode);

/// <summary>
/// Read-only view of the host endpoint tools for Core consumers (the project brief): the ones the current MCP caller's
/// <c>tools/list</c> offers. Implemented by Beacon.MCP when the host calls <c>AddHostEndpointTools</c>; absent otherwise.
/// </summary>
public interface IHostEndpointToolCatalog
{
    /// <summary>The caller's tools in <paramref name="projectId"/>, or null when it has none there.</summary>
    Task<HostEndpointToolListing?> GetForProjectAsync(int projectId, CancellationToken cancellationToken);
}
