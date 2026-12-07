using Beacon.Core.Handlers.McpLearning;
using Beacon.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Integration;

/// <summary>
/// Translation coverage (§4.3) for <see cref="GetLearningStatsHandler"/> on both providers: one statement per table
/// (signals, patterns, patches) carrying the conditional counts, plus the problem-tables grouping, each under the caller's
/// project scope (§1.13). No database: <see cref="ListHandlerHarness"/> captures the SQL.
/// </summary>
[TestFixture]
public class GetLearningStatsTranslationTests
{
    [Test]
    public async Task GetLearningStats_Translates()
    {
        var commands = await Send(sqlServer: false);

        commands.Should().HaveCount(4, "signals, patterns, patches and the problem tables: one statement each");
        var signals = commands.Single(x => x.Contains("created_time >= @last7Days"));
        signals.Should().Contain("FILTER (WHERE m0.created_time >= @last30Days)").And.Contain("FILTER (WHERE m0.is_successful)");
        signals.Should().Contain("FROM beacon.mcp_query_signals").And.Contain("m.project_id = ANY (@ids)");
        var patterns = commands.Single(x => x.Contains("FROM beacon.mcp_learned_patterns"));
        patterns.Should().Contain("status IN (1, 3)").And.Contain("\"Rejected\"").And.Contain("m.project_id = ANY (@ids)");
        var patches = commands.Single(x => x.Contains("FROM beacon.mcp_documentation_patches"));
        patches.Should().Contain("\"Applied\"").And.Contain("\"Proposed\"").And.Contain("m.project_id = ANY (@ids)");
    }

    [Test]
    public async Task GetLearningStats_SqlServer_Translates()
    {
        var commands = await Send(sqlServer: true);

        commands.Should().HaveCount(4, "signals, patterns, patches and the problem tables: one statement each");
        var signals = commands.Single(x => x.Contains("@last7Days"));
        signals.Should().Contain("@last30Days").And.Contain("[IsSuccessful]").And.Contain("[beacon].[McpQuerySignals]");
        signals.Should().Contain("[m].[ProjectId] IN (@ids1, @ids2)");
        var patterns = commands.Single(x => x.Contains("[beacon].[McpLearnedPatterns]"));
        patterns.Should().Contain("[Rejected]").And.Contain("[m].[ProjectId] IN (@ids1, @ids2)");
        var patches = commands.Single(x => x.Contains("[beacon].[McpDocumentationPatches]"));
        patches.Should().Contain("[Applied]").And.Contain("[Proposed]").And.Contain("[m].[ProjectId] IN (@ids1, @ids2)");
    }

    [Test]
    public async Task GetLearningStats_EmptyTables_AnswerZeros()
    {
        var answer = await new ListHandlerHarness(TestProjectAccess.ReadableIn(1, 2)).AnswerAsync(
            new GetLearningStatsQuery(), new SqlCapture().ThenNoRows().ThenNoRows().ThenNoRows().ThenNoRows().Factory());

        var stats = (LearningStatsResult)answer!;
        stats.TotalSignals.Should().Be(0);
        stats.Signals7d.Should().Be(0);
        stats.Signals30d.Should().Be(0);
        stats.SuccessRate.Should().Be(0);
        stats.PatternsApproved.Should().Be(0);
        stats.PatternsPending.Should().Be(0);
        stats.PatternsRejected.Should().Be(0);
        stats.PatchesApplied.Should().Be(0);
        stats.PatchesProposed.Should().Be(0);
        stats.ProblemTables.Should().BeEmpty();
    }

    private static async Task<IReadOnlyList<string>> Send(bool sqlServer)
    {
        return await new ListHandlerHarness(TestProjectAccess.ReadableIn(1, 2), sqlServer).SendAsync(new GetLearningStatsQuery());
    }
}
