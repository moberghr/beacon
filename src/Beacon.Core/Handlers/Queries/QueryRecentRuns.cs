using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.Handlers.Queries;

/// <summary>
/// The newest stored runs of the queries on one page of the query list, for its run strip. Only runs the caller may read
/// (<see cref="StoredRunAccess"/>) count, so the strip never shows more than the run history does. Runs hang off
/// subscriptions; an archived subscription's runs are still that query's runs.
/// </summary>
internal static class QueryRecentRuns
{
    /// <summary>How many runs the strip shows per query.</summary>
    public const int PerQuery = 12;

    public static async Task<Dictionary<int, QueryRunSummary>> ReadAsync(
        BeaconContext context,
        StoredRunScope runScope,
        IReadOnlyCollection<int> queryIds,
        CancellationToken cancellationToken)
    {
        if (queryIds.Count == 0)
        {
            return [];
        }

        var subscriptions = await SubscriptionsOf(context, queryIds).ToListAsync(cancellationToken);
        if (subscriptions.Count == 0)
        {
            return [];
        }

        var subscriptionIds = subscriptions
            .Select(x => x.Id)
            .ToList();
        var runs = await NewestPerSubscription(context, runScope, subscriptionIds).ToListAsync(cancellationToken);

        var queryOf = subscriptions.ToDictionary(x => x.Id, x => x.QueryId);

        return runs
            .GroupBy(x => queryOf[x.SubscriptionId])
            .ToDictionary(x => x.Key, x => Summarise(x));
    }

    internal static IQueryable<SubscriptionQuery> SubscriptionsOf(BeaconContext context, IReadOnlyCollection<int> queryIds) =>
        context.Subscriptions
            .IgnoreQueryFilters()
            .Where(x => queryIds.Contains(x.QueryId))
            .Select(x =>
                new SubscriptionQuery(x.Id, x.QueryId));

    /// <summary>
    /// At most <see cref="PerQuery"/> newest readable runs of each subscription: a query's newest runs are among them,
    /// whichever of its subscriptions made them, and the rows returned stay bounded by the page. EF ranks the runs with
    /// ROW_NUMBER per subscription, so the subscription filter is repeated on the ranked rows: without it the ranking
    /// would read the whole run history.
    /// </summary>
    internal static IQueryable<StoredRun> NewestPerSubscription(BeaconContext context, StoredRunScope runScope, List<int> subscriptionIds) =>
        context.QueryExecutionHistory
            .Where(x => subscriptionIds.Contains(x.SubscriptionId))
            .Select(x => x.SubscriptionId)
            .Distinct()
            .SelectMany(x => context.QueryExecutionHistory
                .WhereReadableWithin(context, runScope)
                .Where(y => subscriptionIds.Contains(y.SubscriptionId))
                .Where(y => y.SubscriptionId == x)
                .OrderByDescending(y => y.CreatedTime)
                .ThenByDescending(y => y.Id)
                .Take(PerQuery))
            .Select(x =>
                new StoredRun(x.Id, x.SubscriptionId, x.CreatedTime, x.ExecutionTimeMs, x.NotificationStatus));

    private static QueryRunSummary Summarise(IEnumerable<StoredRun> runs)
    {
        var newest = runs
            .OrderByDescending(x => x.CreatedTime)
            .ThenByDescending(x => x.Id)
            .Take(PerQuery)
            .ToList();

        // Oldest first: the strip reads left to right, like the Home status rail.
        var outcomes = newest
            .Select(x => RunOutcome.Of(x.Status))
            .Reverse()
            .ToList();

        return new QueryRunSummary(outcomes, newest.Average(x => x.ExecutionTimeMs), newest[0].CreatedTime);
    }

    internal sealed record SubscriptionQuery(int Id, int QueryId);

    internal sealed record StoredRun(int Id, int SubscriptionId, DateTime CreatedTime, double ExecutionTimeMs, NotificationStatus Status);
}

internal sealed record QueryRunSummary(IReadOnlyList<string> Outcomes, double AverageExecutionMs, DateTime LastRunTime);
