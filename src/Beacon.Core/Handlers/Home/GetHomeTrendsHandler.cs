using Beacon.Core.Data;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Notifications;

namespace Beacon.Core.Handlers.Home;

internal sealed class GetHomeTrendsHandler(IDbContextFactory<BeaconContext> contextFactory, IProjectAccessEvaluator projectAccess)
    : IRequestHandler<GetHomeTrendsQuery, GetHomeTrendsResult>
{
    public async Task<GetHomeTrendsResult> HandleAsync(GetHomeTrendsQuery request, CancellationToken cancellationToken)
    {
        var days = request.WindowDays;
        var readable = (await projectAccess.GetScopeAsync(cancellationToken)).For(ProjectAction.Read);
        var runScope = StoredRunScope.From(readable);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // Every section counts only what the caller may read: subscriptions as their query, runs and their notifications
        // by the run rule, anomalies by their subscription, data sources by their projects. Recipients are project-less.
        var subscriptions = context.Subscriptions
            .WhereAllSourcesInOneProject(context, readable, x => x.Query.Steps.Select(y => y.DataSourceId), x => x.Query.OwnerUserId);
        var runs = context.QueryExecutionHistory.WhereReadableWithin(context, runScope);
        var notifications = context.Notifications.WhereRunReadableWithin(context, runScope);
        var anomalies = readable.Ids == null
            ? context.AnomalyEvents
            : context.AnomalyEvents.Where(x => subscriptions.Any(y => y.Id == x.SubscriptionId));

        var now = DateTime.UtcNow;
        var windowStart = now.AddDays(-days);
        var priorStart = now.AddDays(-days * 2);

        // ── Subscriptions ──────────────────────────────────────────────
        // Global query filter on ArchivableBaseEntity already excludes archived rows.
        var totalSubscriptions = await subscriptions
            .CountAsync(cancellationToken);

        var subscriptionsDaysAgo = await subscriptions
            .Where(x => x.CreatedTime <= windowStart)
            .CountAsync(cancellationToken);

        var subscriptionDelta = totalSubscriptions - subscriptionsDaysAgo;

        // Subscriptions created per day over the last 14 days (for sparkline)
        var subDaily14 = await subscriptions
            .Where(x => x.CreatedTime >= now.AddDays(-14))
            .GroupBy(x => UtcBuckets.Day(x.CreatedTime))
            .Select(x =>
                new
                {
                    Date = x.Key,
                    Count = x.Count()
                })
            .ToListAsync(cancellationToken);

        var subscriptionsSpark = HomeTrendsBuilders.BuildDailyCounts(
            subDaily14.ToDictionary(x => x.Date, x => x.Count), 14, now);

        // ── Query executions ───────────────────────────────────────────
        // One row per (day, duration rounded to a whole millisecond) with its count and exact total: the counts,
        // average, daily trend and percentiles below all derive from it, so the rows read stay bounded by days x
        // distinct whole-millisecond durations instead of every run; percentiles are exact to 1 ms.
        var execDistribution = await runs
            .Where(x => x.CreatedTime >= windowStart)
            .GroupBy(x =>
                new
                {
                    Date = UtcBuckets.Day(x.CreatedTime),
                    Ms = Math.Round(x.ExecutionTimeMs)
                })
            .Select(x =>
                new
                {
                    x.Key.Date,
                    x.Key.Ms,
                    Count = x.Count(),
                    TotalMs = x.Sum(y => y.ExecutionTimeMs)
                })
            .ToListAsync(cancellationToken);

        var execsPrior = await runs
            .Where(x => x.CreatedTime >= priorStart)
            .Where(x => x.CreatedTime < windowStart)
            .CountAsync(cancellationToken);

        var queryExecutions30d = execDistribution.Sum(x => x.Count);
        var queryExecutionsDeltaPct = execsPrior > 0
            ? Math.Round((decimal)(queryExecutions30d - execsPrior) / execsPrior * 100, 1)
            : 0m;

        // Sparkline: daily counts over last 14 days, aggregated server-side
        var execDaily14 = await runs
            .Where(x => x.CreatedTime >= now.AddDays(-14))
            .GroupBy(x => UtcBuckets.Day(x.CreatedTime))
            .Select(x =>
                new
                {
                    Date = x.Key,
                    Count = x.Count()
                })
            .ToListAsync(cancellationToken);

        var queriesSpark = HomeTrendsBuilders.BuildDailyCounts(
            execDaily14.ToDictionary(x => x.Date, x => x.Count), 14, now);

        // 30-day trend for line chart
        var execCountsByDay = execDistribution
            .GroupBy(x => x.Date)
            .ToDictionary(x => x.Key, x => x.Sum(y => y.Count));

        var queryTrend30d = HomeTrendsBuilders.BuildDailyCounts(execCountsByDay, days, now);

        // ── Performance metrics ────────────────────────────────────────
        var avgExecutionMs = queryExecutions30d > 0
            ? (decimal)(execDistribution.Sum(x => x.TotalMs) / queryExecutions30d)
            : 0m;

        var priorAverageMs = await runs
            .Where(x => x.CreatedTime >= priorStart)
            .Where(x => x.CreatedTime < windowStart)
            .Select(x => (double?)x.ExecutionTimeMs)
            .AverageAsync(cancellationToken);

        var priorAvg = (decimal)(priorAverageMs ?? 0d);
        var avgExecutionDeltaPct = priorAvg > 0
            ? Math.Round((avgExecutionMs - priorAvg) / priorAvg * 100, 1)
            : 0m;

        // Per-subscription average execution times for fastest/slowest
        var subExecTimes = await runs
            .Where(x => x.CreatedTime >= windowStart)
            .GroupBy(x => x.SubscriptionId)
            .Select(x =>
                new
                {
                    SubscriptionId = x.Key,
                    AvgMs = x.Average(y => y.ExecutionTimeMs)
                })
            .ToListAsync(cancellationToken);

        int? fastestSubId = null;
        decimal fastestMs = 0m;
        int? slowestSubId = null;
        decimal slowestMs = 0m;

        if (subExecTimes.Count > 0)
        {
            var fastest = subExecTimes.MinBy(x => x.AvgMs)!;
            var slowest = subExecTimes.MaxBy(x => x.AvgMs)!;
            fastestSubId = fastest.SubscriptionId;
            fastestMs = (decimal)fastest.AvgMs;
            slowestSubId = slowest.SubscriptionId;
            slowestMs = (decimal)slowest.AvgMs;
        }

        // Look up query names for fastest/slowest subscriptions
        string? fastestQueryName = null;
        decimal fastestQueryDeltaMs = 0m;
        string? slowestQueryName = null;
        decimal slowestQueryDeltaMs = 0m;

        if (fastestSubId.HasValue)
        {
            fastestQueryName = await subscriptions
                .Where(x => x.Id == fastestSubId.Value)
                .Select(x => x.Query.Name)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (slowestSubId.HasValue)
        {
            slowestQueryName = await subscriptions
                .Where(x => x.Id == slowestSubId.Value)
                .Select(x => x.Query.Name)
                .FirstOrDefaultAsync(cancellationToken);
        }

        // ── Perf histogram: per-day buckets ───────────────────────────
        var execsWithTime = execDistribution
            .Select(x => (x.Date, x.Ms, x.Count))
            .ToList();

        var perfBuckets = HomeTrendsBuilders.BuildPerfBuckets(execsWithTime, days, now);

        // ── Notifications ──────────────────────────────────────────────
        // Per-day counts aggregated server-side; the window total derives from them.
        var notifDaily = await notifications
            .Where(x => x.SentAt >= windowStart)
            .GroupBy(x => UtcBuckets.Day(x.SentAt))
            .Select(x =>
                new
                {
                    Date = x.Key,
                    Count = x.Count()
                })
            .ToListAsync(cancellationToken);

        var notificationsPrior = await notifications
            .Where(x => x.SentAt >= priorStart)
            .Where(x => x.SentAt < windowStart)
            .CountAsync(cancellationToken);

        var notificationsSent30d = notifDaily.Sum(x => x.Count);
        var notificationsDelta = notificationsSent30d - notificationsPrior;

        var notifDaily14 = await notifications
            .Where(x => x.SentAt >= now.AddDays(-14))
            .GroupBy(x => UtcBuckets.Day(x.SentAt))
            .Select(x =>
                new
                {
                    Date = x.Key,
                    Count = x.Count()
                })
            .ToListAsync(cancellationToken);

        var notificationsSpark = HomeTrendsBuilders.BuildDailyCounts(
            notifDaily14.ToDictionary(x => x.Date, x => x.Count), 14, now);

        var notificationsTrend30d = HomeTrendsBuilders.BuildDailyCounts(
            notifDaily.ToDictionary(x => x.Date, x => x.Count), days, now);

        // ── Anomalies ──────────────────────────────────────────────────
        // Using AnomalyEvent: open = not Acknowledged, acknowledged = Acknowledged
        var anomaliesOpen = await anomalies
            .Where(x => !x.Acknowledged)
            .CountAsync(cancellationToken);

        var anomaliesAcknowledged = await anomalies
            .Where(x => x.Acknowledged)
            .Where(x => x.DetectedTime >= windowStart)
            .CountAsync(cancellationToken);

        var anomaliesPrior = await anomalies
            .Where(x => x.DetectedTime >= priorStart)
            .Where(x => x.DetectedTime < windowStart)
            .CountAsync(cancellationToken);

        var anomaliesCurrent = await anomalies
            .Where(x => x.DetectedTime >= windowStart)
            .CountAsync(cancellationToken);

        var anomaliesDelta = anomaliesCurrent - anomaliesPrior;

        var anomaliesDaily14 = await anomalies
            .Where(x => x.DetectedTime >= now.AddDays(-14))
            .GroupBy(x => UtcBuckets.Day(x.DetectedTime))
            .Select(x =>
                new
                {
                    Date = x.Key,
                    Count = x.Count()
                })
            .ToListAsync(cancellationToken);

        var anomaliesSpark = HomeTrendsBuilders.BuildDailyCounts(
            anomaliesDaily14.ToDictionary(x => x.Date, x => x.Count), 14, now);

        // ── System overview counts ─────────────────────────────────────
        // Global query filter on ArchivableBaseEntity already excludes archived rows.
        var dataSourcesOnline = await context.DataSources
            .WhereSourceAccessible(context, readable, x => x.Id)
            .CountAsync(cancellationToken);

        var recipientsCount = await context.Recipients
            .CountAsync(cancellationToken);

        // Integrations: count distinct NotificationType values among active recipients
        // (represents distinct channel types configured, e.g. Email, Webhook, Teams, etc.)
        var integrationsCount = await context.Recipients
            .Select(x => (int)x.NotificationType)
            .Distinct()
            .CountAsync(cancellationToken);

        return new GetHomeTrendsResult(
            TotalSubscriptions: totalSubscriptions,
            SubscriptionDelta: subscriptionDelta,
            QueryExecutions30d: queryExecutions30d,
            QueryExecutionsDelta: queryExecutionsDeltaPct,
            NotificationsSent30d: notificationsSent30d,
            NotificationsDelta: notificationsDelta,
            AnomaliesOpen: anomaliesOpen,
            AnomaliesAcknowledged: anomaliesAcknowledged,
            AnomaliesDelta: anomaliesDelta,
            AvgExecutionMs: Math.Round(avgExecutionMs, 1),
            AvgExecutionDeltaPct: avgExecutionDeltaPct,
            FastestQueryName: fastestQueryName,
            FastestQueryMs: Math.Round(fastestMs, 1),
            FastestQueryDeltaMs: fastestQueryDeltaMs,
            SlowestQueryName: slowestQueryName,
            SlowestQueryMs: Math.Round(slowestMs, 1),
            SlowestQueryDeltaMs: slowestQueryDeltaMs,
            DataSourcesOnline: dataSourcesOnline,
            RecipientsCount: recipientsCount,
            IntegrationsCount: integrationsCount,
            SubscriptionsSpark: subscriptionsSpark,
            QueriesSpark: queriesSpark,
            NotificationsSpark: notificationsSpark,
            AnomaliesSpark: anomaliesSpark,
            QueryTrend30d: queryTrend30d,
            NotificationsTrend30d: notificationsTrend30d,
            PerfBuckets: perfBuckets
        );
    }

}

/// <summary>Trends over the last <c>Days</c> days (1 to 90; a value outside that range is clamped).</summary>
public record GetHomeTrendsQuery(int Days = 30) : IRequest<GetHomeTrendsResult>, IProjectFilteredRequest
{
    public const int MinDays = 1;

    public const int MaxDays = 90;

    /// <summary>The window the trends cover: <see cref="Days"/> clamped to 1 to 90 days.</summary>
    public int WindowDays => Math.Clamp(Days, MinDays, MaxDays);
}

public record GetHomeTrendsResult(
    int TotalSubscriptions,
    int SubscriptionDelta,
    int QueryExecutions30d,
    decimal QueryExecutionsDelta,
    int NotificationsSent30d,
    int NotificationsDelta,
    int AnomaliesOpen,
    int AnomaliesAcknowledged,
    int AnomaliesDelta,
    decimal AvgExecutionMs,
    decimal AvgExecutionDeltaPct,
    string? FastestQueryName,
    decimal FastestQueryMs,
    decimal FastestQueryDeltaMs,
    string? SlowestQueryName,
    decimal SlowestQueryMs,
    decimal SlowestQueryDeltaMs,
    int DataSourcesOnline,
    int RecipientsCount,
    int IntegrationsCount,
    List<int> SubscriptionsSpark,
    List<int> QueriesSpark,
    List<int> NotificationsSpark,
    List<int> AnomaliesSpark,
    List<int> QueryTrend30d,
    List<int> NotificationsTrend30d,
    List<HomePerfBucket> PerfBuckets
);

public record HomePerfBucket(string Label, decimal AvgMs, decimal P50Ms, decimal P95Ms, decimal P99Ms);
