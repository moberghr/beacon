namespace Beacon.Core.HostEndpoints;

/// <summary>One argument of a host endpoint tool, as the administration page shows it.</summary>
/// <param name="Source">Where it is sent: <c>Route</c>, <c>Query</c>, <c>Header</c>, <c>Form</c> or <c>Body</c>.</param>
/// <param name="Type">The JSON schema type (<c>string</c>, <c>integer</c>, <c>object</c>, …); null when the schema names none.</param>
/// <param name="Properties">An object argument's property names; empty otherwise.</param>
public sealed record HostEndpointToolArgument(
    string Name,
    string Source,
    bool Required,
    string? Description,
    string? Type,
    IReadOnlyList<string> Properties);

/// <summary>One discovered host endpoint tool with its route and arguments.</summary>
/// <param name="Name">The declared name (what <c>call_api</c> takes).</param>
/// <param name="ToolName">The MCP tool name (<c>api_&lt;name&gt;</c>).</param>
public sealed record HostEndpointToolDetail(
    string Name,
    string ToolName,
    string Description,
    string HttpMethod,
    string Route,
    bool ReadOnly,
    bool Destructive,
    bool Idempotent,
    IReadOnlyList<HostEndpointToolArgument> Arguments,
    IReadOnlyList<string> BoundFromCaller);

/// <summary>Every host endpoint tool the host exposes, whoever the caller is.</summary>
/// <param name="CatalogMode">True when agents reach the tools through <c>search_api</c> / <c>call_api</c>.</param>
/// <param name="NotExposed">
/// The startup warnings about marked endpoints, one line each: a read-only tool on another verb than GET or HEAD, which
/// is left out only when the host turned <c>AllowReadOnlyPost</c> off (the line says which). An endpoint that cannot
/// be a tool at all stops startup and never reaches this list.
/// </param>
public sealed record HostEndpointToolInventory(
    string ProjectName,
    bool CatalogMode,
    int NamedToolLimit,
    bool WriteToolsAllowed,
    IReadOnlyList<HostEndpointToolDetail> Tools,
    IReadOnlyList<string> NotExposed);

/// <summary>
/// The whole set of host endpoint tools for the administration page: unlike <see cref="IHostEndpointToolCatalog"/> it is
/// not filtered by an MCP caller, so its reader is gated by a permission. Implemented by Beacon.MCP when the host calls
/// <c>AddHostEndpointTools</c>; absent otherwise.
/// </summary>
public interface IHostEndpointToolInventory
{
    HostEndpointToolInventory Get();
}
