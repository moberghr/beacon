using Beacon.Core.Authorization;
using Beacon.Core;
using Beacon.Core.Data;
using Beacon.Core.Handlers.McpOverview;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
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

        var result = await handler.HandleAsync(new GetMcpOverviewQuery(), CancellationToken.None);

        result.BuiltInTools.Should().Equal(new McpOverviewBuiltInTool("get_context", "Project Overview"), new McpOverviewBuiltInTool("search", "Search Catalog"));
        result.SavedQueryNamedToolLimit.Should().Be(7);
    }

    [Test]
    public async Task TheOverview_Fails_OnAHostWithoutTheMcpLayer()
    {
        var handler = new GetMcpOverviewHandler(new BeaconConfiguration());

        var act = () => handler.HandleAsync(new GetMcpOverviewQuery(), CancellationToken.None);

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

    [Test]
    public async Task McpOverviewSavedQueries_ForAProjectTheCallerCannotRead_ReadsNothing()
    {
        var commands = await new ListHandlerHarness(Restricted).SendAsync(new GetMcpOverviewSavedQueriesQuery { ProjectId = 2 });

        commands.Should().BeEmpty("a project outside the readable set lists nothing, and its links are not read");
    }

    [Test]
    public async Task McpOverviewSavedQueries_ForAProject_ReadsItsLinksFirst_AndStopsWhenItHasNone()
    {
        var capture = await new ListHandlerHarness(Restricted).CaptureAsync(new GetMcpOverviewSavedQueriesQuery { ProjectId = 1 });

        capture.Commands.Should().ContainSingle("a project without readable links lists nothing, so the queries are not read");
        capture.Commands[0].Should().Contain("project_data_sources")
            .And.Contain("allow_migration_writes")
            .And.Contain("disabled_time IS NULL")
            .And.Contain("archived_time IS NULL");
        capture.CommandParameters[0].Values.Should().Contain(1);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void McpOverviewProjectFilter_Translates(bool sqlServer)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var linked = McpOverviewProjectFilter.LinkedSources(context, 7).ToQueryString();
        var candidates = McpOverviewProjectFilter.Candidates(context.Queries.Where(x => x.McpToolEnabled)).ToQueryString();

        linked.Should().Contain(sqlServer ? "[ProjectDataSources]" : "project_data_sources")
            .And.Contain(sqlServer ? "[AllowMigrationWrites]" : "allow_migration_writes")
            .And.Contain(sqlServer ? "[DisabledTime] IS NULL" : "disabled_time IS NULL");
        candidates.Should().Contain(sqlServer ? "[ActiveVersionId] IS NOT NULL" : "active_version_id IS NOT NULL")
            .And.Contain(sqlServer ? "[DataSourceIds]" : "data_source_ids")
            .And.Contain(sqlServer ? "[StepsJson]" : "steps_json")
            .And.Contain("CASE");
    }

    [TestCase(new[] { 1, 2 }, null, ExpectedResult = true, TestName = "Reaches_WhenEveryRecordedSourceIsLinked")]
    [TestCase(new[] { 1, 4 }, null, ExpectedResult = false, TestName = "Reaches_NotWhenARecordedSourceIsNotLinked")]
    [TestCase(new int[0], null, ExpectedResult = false, TestName = "Reaches_NotWhenTheVersionReadsNoSource")]
    [TestCase(null, """[{"stepOrder":1,"dataSourceId":1},{"stepOrder":2,"dataSourceId":3}]""", ExpectedResult = true, TestName = "Reaches_ALegacyVersion_ThroughItsSnapshot")]
    [TestCase(null, """[{"stepOrder":1,"dataSourceId":1},{"stepOrder":2,"dataSourceId":4}]""", ExpectedResult = false, TestName = "Reaches_NotALegacyVersion_WhoseSnapshotNamesAnUnlinkedSource")]
    [TestCase(null, "not json", ExpectedResult = false, TestName = "Reaches_NotALegacyVersion_WhoseSnapshotCannotBeRead")]
    [TestCase(null, null, ExpectedResult = false, TestName = "Reaches_NotAVersionWithoutSourcesOrSnapshot")]
    public bool McpOverviewProjectFilter_Reaches(int[]? recorded, string? stepsJson) =>
        McpOverviewProjectFilter.Reaches(recorded, stepsJson, new HashSet<int> { 1, 2, 3 });

    private sealed class Playground(IReadOnlyList<McpBuiltInTool> tools) : IMcpPlaygroundService
    {
        public IReadOnlyList<string> ToolNames => tools.Select(x => x.Name).ToList();

        public IReadOnlyList<McpBuiltInTool> Tools => tools;

        public Task<McpPlaygroundResult> ExecuteToolAsync(string toolName, Dictionary<string, object?> arguments, int projectId, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
