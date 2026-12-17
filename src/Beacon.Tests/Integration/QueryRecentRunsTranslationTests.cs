using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.Queries;
using Beacon.Core.Notifications;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Beacon.Tests.Integration;

/// <summary>
/// The query list's run strip: the newest stored runs per subscription in one statement on both providers, read under
/// the caller's run scope, with archived subscriptions' runs counted. Statements are translated, never run (§4.7).
/// </summary>
[TestFixture]
public class QueryRecentRunsTranslationTests
{
    private static readonly StoredRunScope RestrictedScope = StoredRunScope.From(new ProjectSet([1], false, []));

    [TestCase(false)]
    [TestCase(true)]
    public void NewestPerSubscription_Unrestricted_Translates(bool sqlServer)
    {
        using var context = Context(sqlServer);

        var sql = QueryRecentRuns.NewestPerSubscription(context, StoredRunScope.Unrestricted, [1, 2]).ToQueryString();

        var ranked = RankedRows(sql);
        ranked.Should().Contain(sqlServer ? "PARTITION BY [q0].[SubscriptionId] ORDER BY [q0].[CreatedTime] DESC, [q0].[Id] DESC" : "PARTITION BY q0.subscription_id ORDER BY q0.created_time DESC, q0.id DESC");
        // Only the page's subscriptions are ranked, never the whole run history.
        ranked.Should().Contain(sqlServer ? "[q0].[SubscriptionId] IN (" : "q0.subscription_id = ANY (@subscriptionIds)");
        sql.Should().Contain(sqlServer ? "[row] <= 12" : "row <= 12");
        sql.Should().NotContain(ProjectLinks(sqlServer), "an unrestricted caller reads every run");
        // Only what the strip needs: never the stored SQL, result rows or error text of a run.
        sql.Should().NotContain(sqlServer ? "[CompiledSql]" : "compiled_sql");
        sql.Should().NotContain(sqlServer ? "[Results]" : "results");
        sql.Should().NotContain(sqlServer ? "[Comment]" : "comment");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NewestPerSubscription_Restricted_CarriesTheRunScope_Translates(bool sqlServer)
    {
        using var context = Context(sqlServer);

        var sql = QueryRecentRuns.NewestPerSubscription(context, RestrictedScope, [1, 2]).ToQueryString();

        // The scope bounds the rows before they are ranked, so an unreadable run never takes one of the 12 places.
        var ranked = RankedRows(sql);
        ranked.Should().Contain(ProjectLinks(sqlServer));
        ranked.Should().Contain(sqlServer ? "[q0].[SubscriptionId] IN (" : "q0.subscription_id = ANY (@subscriptionIds)");
        sql.Should().Contain(sqlServer ? "[row] <= 12" : "row <= 12");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SubscriptionsOf_CountsArchivedSubscriptions_Translates(bool sqlServer)
    {
        using var context = Context(sqlServer);

        var sql = QueryRecentRuns.SubscriptionsOf(context, [100, 200]).ToQueryString();

        sql.Should().Contain(sqlServer ? "[QueryId]" : "query_id");
        sql.Should().NotContain(sqlServer ? "[ArchivedTime]" : "archived_time");
    }

    [Test]
    public async Task ReadAsync_GivesEachQueryItsNewestTwelveRunsOldestFirst_AcrossItsSubscriptions()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var subscriptions = new List<Subscription>
        {
            NewSubscription(1, queryId: 100, archived: false),
            NewSubscription(2, queryId: 100, archived: true),
            NewSubscription(3, queryId: 200, archived: false),
            NewSubscription(4, queryId: 300, archived: false),
        };
        var runs = new List<QueryExecutionHistory>();
        // Query 100: 10 runs on the live subscription (minutes 0–9, 100 ms) and 5 newer ones on the archived one
        // (minutes 10–14, 400 ms), the very newest failed.
        for (var i = 0; i < 10; i++)
        {
            runs.Add(NewRun(1 + i, 1, start.AddMinutes(i), 100, NotificationStatus.NoResults));
        }

        for (var i = 0; i < 5; i++)
        {
            runs.Add(NewRun(20 + i, 2, start.AddMinutes(10 + i), 400, i == 4 ? NotificationStatus.Failed : NotificationStatus.NotificationSent));
        }

        runs.Add(NewRun(40, 3, start.AddMinutes(1), 50, NotificationStatus.Skipped));
        runs.Add(NewRun(41, 3, start.AddMinutes(2), 150, NotificationStatus.Timeout));

        var saved = new List<object>();
        await using var context = new RecordingBeaconContext(
            new Dictionary<Type, object>
            {
                [typeof(Subscription)] = RecordingBeaconContext.MemorySet(subscriptions, saved),
                [typeof(QueryExecutionHistory)] = RecordingBeaconContext.MemorySet(runs, saved),
            },
            saved,
            new SqlCapture());

        var result = await QueryRecentRuns.ReadAsync(context, StoredRunScope.Unrestricted, [100, 200, 300, 999], CancellationToken.None);

        result.Keys.Should().BeEquivalentTo([100, 200], "a query without runs has no summary");

        var first = result[100];
        first.Outcomes.Should().HaveCount(12);
        first.Outcomes.Take(11).Should().OnlyContain(x => x == "ok");
        first.Outcomes[^1].Should().Be("crit", "the newest run is last");
        first.LastRunTime.Should().Be(start.AddMinutes(14));
        // The 12 newest: 7 of the live subscription's (100 ms) and the archived one's 5 (400 ms).
        first.AverageExecutionMs.Should().BeApproximately(((7 * 100) + (5 * 400)) / 12.0, 0.0001);

        var second = result[200];
        second.Outcomes.Should().Equal("warn", "crit");
        second.AverageExecutionMs.Should().Be(100);
        second.LastRunTime.Should().Be(start.AddMinutes(2));
    }

    [Test]
    public async Task ReadAsync_WithoutQueries_ReadsNothing()
    {
        var capture = new SqlCapture();
        await using var context = new RecordingBeaconContext(new Dictionary<Type, object>(), [], capture);

        var result = await QueryRecentRuns.ReadAsync(context, StoredRunScope.Unrestricted, [], CancellationToken.None);

        result.Should().BeEmpty();
        capture.Commands.Should().BeEmpty();
    }

    private static BeaconContext Context(bool sqlServer)
    {
        return sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();
    }

    /// <summary>The subquery that numbers the runs: from ROW_NUMBER to the row-number limit applied on it.</summary>
    private static string RankedRows(string sql)
    {
        var start = sql.IndexOf("ROW_NUMBER() OVER", StringComparison.Ordinal);
        var end = sql.LastIndexOf("<= 12", StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1);
        end.Should().BeGreaterThan(start);

        return sql[start..end];
    }

    private static string ProjectLinks(bool sqlServer)
    {
        return sqlServer ? "[ProjectDataSources]" : "project_data_sources";
    }

    private static Subscription NewSubscription(int id, int queryId, bool archived)
    {
        return new Subscription
        {
            Id = id,
            QueryId = queryId,
            CronExpression = "0 * * * *",
            ArchivedTime = archived ? DateTime.UtcNow : null
        };
    }

    private static QueryExecutionHistory NewRun(int id, int subscriptionId, DateTime time, double ms, NotificationStatus status)
    {
        return new QueryExecutionHistory
        {
            Id = id,
            SubscriptionId = subscriptionId,
            CreatedTime = time,
            ResultCount = 0,
            CompiledSql = "select 1",
            NotificationStatus = status,
            ExecutionTimeMs = ms
        };
    }
}
