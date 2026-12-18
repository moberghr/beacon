using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Data;
using Beacon.Core.Helpers;
using Beacon.Core.SavedQueries;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.Handlers.McpOverview;

/// <summary>
/// The saved queries exposed as MCP tools, among the queries the caller reads, filtered and paged in the SQL (by tool
/// name unless <c>sort</c> says otherwise). Whether a query's active version is approved is read for the page's
/// queries only. A listed query is not yet a tool every caller sees: the MCP server also needs a step shape it can run,
/// a project holding every data source the version reads, and the caller's Run access there.
/// </summary>
internal sealed class GetMcpOverviewSavedQueriesHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IProjectAccessEvaluator projectAccess,
    BeaconConfiguration configuration)
    : IRequestHandler<GetMcpOverviewSavedQueriesQuery, PagedList<McpOverviewSavedQuery>>
{
    public async Task<PagedList<McpOverviewSavedQuery>> Handle(GetMcpOverviewSavedQueriesQuery request, CancellationToken cancellationToken)
    {
        var readable = (await projectAccess.GetScopeAsync(cancellationToken)).For(ProjectAction.Read);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var page = await context.Queries
            .WhereAllSourcesInOneProject(context, readable, x => x.Steps.Select(y => y.DataSourceId), x => x.OwnerUserId)
            .Where(x => x.McpToolEnabled)
            .Where(x => x.McpToolName != null)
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
}

/// <summary>By tool name unless <c>sort</c> says otherwise (<c>toolName</c>, <c>name</c>).</summary>
public record GetMcpOverviewSavedQueriesQuery : ListRequest, IRequest<PagedList<McpOverviewSavedQuery>>, IProjectFilteredRequest;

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
