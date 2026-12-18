using Beacon.Core.Authorization;
using Beacon.Core;
using Beacon.Core.Handlers.McpOverview;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.McpOverview;

/// <summary>
/// The MCP overview: the built-in tools come from the host's MCP layer (and the request fails, not answers an empty
/// list, on a host without one), and the saved-query list filters on exposure and the caller's projects in the SQL.
/// </summary>
[TestFixture]
public class McpOverviewHandlerTests
{
    private static readonly ProjectAccessScope Restricted = TestProjectAccess.Scope(
        new Dictionary<int, ProjectRole> { [1] = ProjectRole.Viewer },
        includesOpen: false,
        notOpen: []);

    [Test]
    public async Task TheOverview_ListsTheHostsBuiltInTools_WithTheirTitles_AndTheConfiguredLimit()
    {
        var configuration = new BeaconConfiguration();
        configuration.SavedQueryTools.NamedToolLimit = 7;
        var handler = new GetMcpOverviewHandler(configuration, new Playground([new McpBuiltInTool("get_context", "Project Overview"), new McpBuiltInTool("search", "Search Catalog")]));

        var result = await handler.Handle(new GetMcpOverviewQuery(), CancellationToken.None);

        result.BuiltInTools.Should().Equal(new McpOverviewBuiltInTool("get_context", "Project Overview"), new McpOverviewBuiltInTool("search", "Search Catalog"));
        result.SavedQueryNamedToolLimit.Should().Be(7);
    }

    [Test]
    public async Task TheOverview_Fails_OnAHostWithoutTheMcpLayer()
    {
        var handler = new GetMcpOverviewHandler(new BeaconConfiguration());

        var act = () => handler.Handle(new GetMcpOverviewQuery(), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*AddBeaconMcp()*");
    }

    [Test]
    public async Task McpOverviewSavedQueries_Translates()
    {
        var commands = await new ListHandlerHarness(Restricted).SendAsync(new GetMcpOverviewSavedQueriesQuery { PageSize = 20 });

        commands.Should().HaveCount(2, "the count, then the page; the approved versions are read only for a page with rows");
        commands.Should().OnlyContain(x => x.Contains("q.mcp_tool_enabled") && x.Contains("q.mcp_tool_name IS NOT NULL") && x.Contains("project_data_sources"));
        commands[1].Should().Contain("ORDER BY q.mcp_tool_name, q.id").And.Contain("LIMIT @");
    }

    [Test]
    public async Task McpOverviewSavedQueries_Translates_OnSqlServer()
    {
        var commands = await new ListHandlerHarness(Restricted, sqlServer: true).SendAsync(new GetMcpOverviewSavedQueriesQuery { PageSize = 20 });

        commands.Should().HaveCount(2);
        commands.Should().OnlyContain(x => x.Contains("[q].[McpToolEnabled] = CAST(1 AS bit)") && x.Contains("[q].[McpToolName] IS NOT NULL") && x.Contains("[ProjectDataSources]"));
        commands[1].Should().Contain("ORDER BY [q].[McpToolName], [q].[Id]").And.Contain("OFFSET @");
    }

    private sealed class Playground(IReadOnlyList<McpBuiltInTool> tools) : IMcpPlaygroundService
    {
        public IReadOnlyList<string> ToolNames => tools.Select(x => x.Name).ToList();

        public IReadOnlyList<McpBuiltInTool> Tools => tools;

        public Task<McpPlaygroundResult> ExecuteToolAsync(string toolName, Dictionary<string, object?> arguments, int projectId, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
