using Beacon.Core.Data;
using Beacon.Core.Helpers;
using Beacon.Core.Models.Queries;
using Beacon.Core.Services;
using Warp.Core.Handlers;
using Beacon.Core.Authorization;
using Beacon.Core.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.Handlers.Queries;

internal sealed class GetQueriesHandler(
    IQueryService queryService,
    IProjectAccessEvaluator projectAccess,
    IDbContextFactory<BeaconContext> contextFactory)
    : IRequestHandler<GetQueriesQuery, PagedList<QueryListItem>>
{
    public async Task<PagedList<QueryListItem>> HandleAsync(GetQueriesQuery request, CancellationToken cancellationToken)
    {
        var scope = await projectAccess.GetScopeAsync(cancellationToken);
        var readable = scope.For(ProjectAction.Read);
        var serviceRequest = new GetQueriesRequest
        {
            Readable = readable,
            Page = request.Page,
            PageSize = request.PageSize,
            Sort = request.Sort,
            QueryId = request.QueryId,
            DataSourceId = request.DataSourceId,
            QueryName = request.QueryName,
            FolderId = request.FolderId,
            SearchTerm = request.SearchTerm,
        };

        var page = await queryService.GetQueries(serviceRequest, cancellationToken);

        var queryIds = page.Items
            .Where(x => x.QueryId.HasValue)
            .Select(x => x.QueryId!.Value)
            .ToList();

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var runs = await QueryRecentRuns.ReadAsync(context, StoredRunScope.From(readable), queryIds, cancellationToken);

        return page.Map(x => ToListItem(x, x.QueryId.HasValue ? runs.GetValueOrDefault(x.QueryId.Value) : null));
    }

    private static QueryListItem ToListItem(QueryData query, QueryRunSummary? runs) =>
        new()
        {
            QueryId = query.QueryId,
            Name = query.Name,
            Description = query.Description,
            FolderId = query.FolderId,
            FolderPath = query.FolderPath,
            CreatedTime = query.CreatedTime,
            SubscriptionsCount = query.SubscriptionsCount,
            Steps = query.Steps,
            AiActorId = query.AiActorId,
            AiActorName = query.AiActorName,
            RecentRuns = runs?.Outcomes ?? [],
            AverageExecutionMs = runs?.AverageExecutionMs,
            LastRunTime = runs?.LastRunTime,
        };
}

/// <summary>Newest first unless <c>sort</c> says otherwise.</summary>
public record GetQueriesQuery : ListRequest, IRequest<PagedList<QueryListItem>>, IProjectFilteredRequest
{
    [ProjectScopeExempt("filter only: the list is scope-filtered")]
    public int? QueryId { get; init; }

    [ProjectScopeExempt("filter only: the list is scope-filtered")]

    public int? DataSourceId { get; init; }

    public string? QueryName { get; init; }

    /// <summary>Null shows every folder; -1 shows only root-level queries.</summary>
    [ProjectScopeExempt("filter only: the list is scope-filtered")]
    public int? FolderId { get; init; }

    /// <summary>Case-insensitive partial match on the name.</summary>
    public string? SearchTerm { get; init; }
}

/// <summary>
/// One query in the list: the query as listed, with how its newest stored runs went. The run values cover only the runs
/// the caller may read; a query that never ran, or whose runs the caller may not read, has none.
/// </summary>
public class QueryListItem : QueryData
{
    /// <summary>
    /// The outcome of each of the newest runs, oldest first, at most 12: <c>ok</c>, <c>warn</c> (skipped) or
    /// <c>crit</c> (failed or timed out).
    /// </summary>
    public IReadOnlyList<string> RecentRuns { get; init; } = [];

    /// <summary>The average execution time of the runs in <see cref="RecentRuns"/>, in milliseconds.</summary>
    public double? AverageExecutionMs { get; init; }

    /// <summary>When the newest of those runs was recorded (UTC).</summary>
    public DateTime? LastRunTime { get; init; }
}
