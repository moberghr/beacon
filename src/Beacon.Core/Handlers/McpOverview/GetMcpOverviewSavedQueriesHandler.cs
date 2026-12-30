using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Helpers;
using Beacon.Core.SavedQueries;
using Beacon.Core.Services;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.Handlers.McpOverview;

/// <summary>
/// The saved queries exposed as MCP tools, among the queries the caller reads, filtered and paged in the SQL (by tool
/// name unless <c>sort</c> says otherwise). Whether a query's active version is approved is read for the page's
/// queries only. A listed query is not yet a tool every caller sees: the MCP server also needs a step shape it can run,
/// a project holding every data source the version reads, and the caller's Run access there. With
/// <see cref="GetMcpOverviewSavedQueriesQuery.ProjectId"/> the list keeps the queries that project holds, as the MCP
/// server decides it (<see cref="McpOverviewProjectFilter"/>); a project the caller cannot read lists nothing.
/// </summary>
internal sealed class GetMcpOverviewSavedQueriesHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IProjectAccessEvaluator projectAccess,
    BeaconConfiguration configuration)
    : IRequestHandler<GetMcpOverviewSavedQueriesQuery, PagedList<McpOverviewSavedQuery>>
{
    public async Task<PagedList<McpOverviewSavedQuery>> HandleAsync(GetMcpOverviewSavedQueriesQuery request, CancellationToken cancellationToken)
    {
        var readable = (await projectAccess.GetScopeAsync(cancellationToken)).For(ProjectAction.Read);

        // Filter only: a project the caller cannot read lists nothing, and nothing about its links is read.
        if (request.ProjectId is { } chosenProjectId && !readable.Contains(chosenProjectId))
        {
            return PagedList<McpOverviewSavedQuery>.Create([], 0, request.PageSizeOrDefault);
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var exposed = context.Queries
            .WhereAllSourcesInOneProject(context, readable, x => x.Steps.Select(y => y.DataSourceId), x => x.OwnerUserId)
            .Where(x => x.McpToolEnabled)
            .Where(x => x.McpToolName != null);

        if (request.ProjectId is { } projectId)
        {
            var reaching = await QueriesReachingProjectAsync(context, exposed, projectId, cancellationToken);
            if (reaching.Count == 0)
            {
                return PagedList<McpOverviewSavedQuery>.Create([], 0, request.PageSizeOrDefault);
            }

            exposed = exposed.Where(x => reaching.Contains(x.Id));
        }

        var page = await exposed
            .Select(x =>
                new McpOverviewSavedQueryRow
                {
                    QueryId = x.Id,
                    Name = x.Name,
                    ToolName = x.McpToolName!,
                    Description = x.McpToolDescription ?? x.Description
                })
            .ToPagedListAsync(request, cancellationToken, defaultSort: "toolName", tiebreaker: nameof(McpOverviewSavedQueryRow.QueryId));

        var queryIds = page.Items
            .Select(x => x.QueryId)
            .ToList();

        // Read for the page's queries only: the listing above stays one filtered, paged statement.
        var runnable = queryIds.Count == 0
            ? []
            : await context.Queries
                .Where(x => queryIds.Contains(x.Id))
                .WhereHasRunnableVersion(context, SavedQueryRunnableVersion.RequiresApprovedHash(configuration))
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);

        return page.Map(x =>
            new McpOverviewSavedQuery
            {
                QueryId = x.QueryId,
                Name = x.Name,
                ToolName = SavedQueryToolRules.ToolNamePrefix + x.ToolName,
                Description = x.Description,
                HasRunnableVersion = runnable.Contains(x.QueryId)
            });
    }

    // Decided in memory: a version recorded before Beacon kept its data sources names them only in its StepsJson.
    private static async Task<List<int>> QueriesReachingProjectAsync(
        BeaconContext context,
        IQueryable<Query> exposed,
        int projectId,
        CancellationToken cancellationToken)
    {
        var linked = await McpOverviewProjectFilter.LinkedSources(context, projectId)
            .ToListAsync(cancellationToken);
        if (linked.Count == 0)
        {
            return [];
        }

        var candidates = await McpOverviewProjectFilter.Candidates(exposed)
            .ToListAsync(cancellationToken);
        var linkedSet = linked.ToHashSet();

        return candidates
            .Where(x => McpOverviewProjectFilter.Reaches(x.DataSourceIds, x.StepsJson, linkedSet))
            .Select(x => x.QueryId)
            .ToList();
    }
}

/// <summary>By tool name unless <c>sort</c> says otherwise (<c>toolName</c>, <c>name</c>).</summary>
public record GetMcpOverviewSavedQueriesQuery : ListRequest, IRequest<PagedList<McpOverviewSavedQuery>>, IProjectFilteredRequest
{
    /// <summary>
    /// Only the queries this project holds: every data source the active version reads is linked to it. A project the
    /// caller cannot read, or an archived one, lists nothing.
    /// </summary>
    [ProjectScopeExempt("filter only: the list is scope-filtered")]
    public int? ProjectId { get; init; }
}

public class McpOverviewSavedQuery
{
    public int QueryId { get; init; }
    public string Name { get; init; } = null!;

    /// <summary>The tool as an MCP client names it (<c>q_&lt;name&gt;</c>).</summary>
    public string ToolName { get; init; } = null!;
    public string? Description { get; init; }

    /// <summary>
    /// Whether the query's active version is an approved one. Without it the MCP server does not serve the tool; with
    /// it the tool still reaches only callers whose project holds every data source the version reads.
    /// </summary>
    public bool HasRunnableVersion { get; init; }
}

internal sealed class McpOverviewSavedQueryRow
{
    public int QueryId { get; init; }
    public string Name { get; init; } = null!;
    public string ToolName { get; init; } = null!;
    public string? Description { get; init; }
}

/// <summary>
/// Whether a project holds an exposed query, as the MCP server decides which projects see its tool
/// (<see cref="SavedQueryToolSource"/>): every data source the active version reads has a readable link to the live
/// project, and the data source is not archived.
/// </summary>
internal static class McpOverviewProjectFilter
{
    /// <summary>The data sources linked to the project that Beacon reads; none for an archived project.</summary>
    public static IQueryable<int> LinkedSources(BeaconContext context, int projectId) =>
        context.ProjectDataSources
            .WhereReadable()
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Project.ArchivedTime == null)
            .Where(x => x.DataSource.ArchivedTime == null)
            .Select(x => x.DataSourceId);

    /// <summary>The queries with an active version, and its recorded data sources (its StepsJson only where none are recorded).</summary>
    public static IQueryable<McpOverviewCandidate> Candidates(IQueryable<Query> exposed) =>
        exposed
            .Where(x => x.ActiveVersionId != null)
            .Select(x =>
                new McpOverviewCandidate
                {
                    QueryId = x.Id,
                    DataSourceIds = x.ActiveVersion!.DataSourceIds,
                    StepsJson = x.ActiveVersion.DataSourceIds == null ? x.ActiveVersion.StepsJson : null
                });

    /// <summary>
    /// True when the version reads at least one data source and every one is in <paramref name="linked"/>; false when a
    /// legacy snapshot cannot be read.
    /// </summary>
    public static bool Reaches(int[]? recorded, string? stepsJson, IReadOnlySet<int> linked)
    {
        var sources = QueryVersionSources.Of(recorded, stepsJson);

        return sources is { Count: > 0 } && sources.All(linked.Contains);
    }
}

internal sealed class McpOverviewCandidate
{
    public int QueryId { get; init; }
    public int[]? DataSourceIds { get; init; }
    public string? StepsJson { get; init; }
}
