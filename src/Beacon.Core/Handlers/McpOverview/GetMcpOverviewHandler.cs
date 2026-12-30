using Beacon.Core.Authorization;
using Beacon.Core.Handlers.Mcp.RunMcpTool;
using Beacon.Core.Services;
using Warp.Core.Handlers;

namespace Beacon.Core.Handlers.McpOverview;

/// <summary>
/// What this host's MCP server serves on its own: the built-in tools it registered, each with the title an MCP client
/// shows for it, and how many saved-query tools are listed by name before the two generic ones replace them.
/// </summary>
internal sealed class GetMcpOverviewHandler(
    BeaconConfiguration configuration,
    IMcpPlaygroundService? playgroundService = null)
    : IRequestHandler<GetMcpOverviewQuery, McpOverviewResult>
{
    public Task<McpOverviewResult> HandleAsync(GetMcpOverviewQuery request, CancellationToken cancellationToken)
    {
        if (playgroundService == null)
        {
            throw new InvalidOperationException(McpDisabled.Message);
        }

        var builtInTools = playgroundService.Tools
            .Select(x => new McpOverviewBuiltInTool(x.Name, x.Title))
            .ToList();

        return Task.FromResult(new McpOverviewResult(builtInTools, configuration.SavedQueryTools.NamedToolLimit));
    }
}

[ProjectScopeExempt("tool names, their titles and a configured limit only, no project data")]
public record GetMcpOverviewQuery : IRequest<McpOverviewResult>;

public record McpOverviewResult(IReadOnlyList<McpOverviewBuiltInTool> BuiltInTools, int SavedQueryNamedToolLimit);

/// <param name="Title">The title an MCP client shows for the tool.</param>
public record McpOverviewBuiltInTool(string Name, string Title);
