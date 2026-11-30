using System.Reflection;
using Beacon.AI.Services.LlmProviders;
using Beacon.AI.Services.Mcp;
using Beacon.Core.Models;
using Beacon.Core.Models.Ai;
using Beacon.Core.Services;
using FluentAssertions;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// The model-response cleaner has one implementation (<see cref="SqlResponseCleaner"/>). The ask pipeline refuses a
/// response with no SQL in it; the cross-source join keeps whatever text it got and lets the SQL gate judge it. Without a
/// code fence the SQL starts at the first whole SELECT, WITH or EXPLAIN followed by any whitespace, so a keyword alone on
/// its line is found and a subquery's SELECT never cuts the statement.
/// </summary>
[TestFixture]
public class CleanSqlResponseTests
{
    private const string Fence = "```";

    private static IEnumerable<TestCaseData> Fixtures()
    {
        yield return new TestCaseData("SELECT 1", "SELECT 1", true);
        yield return new TestCaseData("  SELECT 1;  ", "SELECT 1;", true);
        yield return new TestCaseData("SELECT 1; -- done", "SELECT 1;", true);
        yield return new TestCaseData("SELECT 1;;", "SELECT 1;;", true);
        yield return new TestCaseData($"{Fence}sql\nSELECT a FROM t;\n{Fence}", "SELECT a FROM t;", true);
        yield return new TestCaseData($"{Fence}\nSELECT a FROM t\n{Fence}", "SELECT a FROM t", true);
        yield return new TestCaseData($"{Fence}sql\nSELECT a FROM t", "SELECT a FROM t", true);
        yield return new TestCaseData($"Here is the SQL:\n{Fence}sql\nSELECT a FROM t;\n{Fence}\nHope it helps.", "SELECT a FROM t;", true);
        yield return new TestCaseData($"{Fence}sql\nSELECT 1;\n{Fence}\n{Fence}sql\nSELECT 2;\n{Fence}", "SELECT 1;", true);
        yield return new TestCaseData($"{Fence}SELECT 1{Fence}", "SELECT 1", true);
        yield return new TestCaseData("Sure! Here you go: select a from t;", "select a from t;", true);
        yield return new TestCaseData("Answer: WITH x AS (SELECT 1) SELECT * FROM x; thanks", "WITH x AS (SELECT 1) SELECT * FROM x;", true);
        yield return new TestCaseData("Plan: EXPLAIN SELECT 1", "EXPLAIN SELECT 1", true);
        yield return new TestCaseData("SELECT\n1", "SELECT\n1", true);
        yield return new TestCaseData("SELECT\n    a\nFROM t;", "SELECT\n    a\nFROM t;", true);
        yield return new TestCaseData("SELECT\ta FROM t;", "SELECT\ta FROM t;", true);
        yield return new TestCaseData("SELECT\r\n    a\r\nFROM t;", "SELECT\r\n    a\r\nFROM t;", true);
        yield return new TestCaseData("WITH\n  x AS (SELECT 1)\nSELECT * FROM x;", "WITH\n  x AS (SELECT 1)\nSELECT * FROM x;", true);
        yield return new TestCaseData(
            "SELECT\n    c.Id,\n    (SELECT COUNT(*) FROM dbo.CartItem i WHERE i.CartId = c.Id) AS Items\nFROM dbo.Cart c;",
            "SELECT\n    c.Id,\n    (SELECT COUNT(*) FROM dbo.CartItem i WHERE i.CartId = c.Id) AS Items\nFROM dbo.Cart c;",
            true);
        yield return new TestCaseData(
            "WITH\n    Paid AS (SELECT Id FROM dbo.Cart WHERE StatusId = 2)\nSELECT COUNT(*) FROM Paid;",
            "WITH\n    Paid AS (SELECT Id FROM dbo.Cart WHERE StatusId = 2)\nSELECT COUNT(*) FROM Paid;",
            true);
        yield return new TestCaseData("Here it is:\nSELECT\n    a\nFROM t;", "SELECT\n    a\nFROM t;", true);
        yield return new TestCaseData("No preselect of Withdrawals here.", "No preselect of Withdrawals here.", false);
        yield return new TestCaseData("Totals:\nselect\n  a from t;", "select\n  a from t;", true);
        yield return new TestCaseData("I cannot answer that.", "I cannot answer that.", false);
        yield return new TestCaseData("no sql; at all", "no sql;", false);
        yield return new TestCaseData("   ", "", false);
        yield return new TestCaseData("", "", false);
    }

    [TestCaseSource(nameof(Fixtures))]
    public void Clean_ReturnsTheSqlAndSaysWhetherAnyWasFound(string content, string expected, bool found)
    {
        var sql = SqlResponseCleaner.Clean(content, out var foundSql);

        sql.Should().Be(expected);
        foundSql.Should().Be(found || content.Contains(Fence));
    }

    [TestCaseSource(nameof(Fixtures))]
    public void AskPipeline_KeepsItsOutputAndRefusals(string content, string expected, bool found)
    {
        var type = typeof(SqlGenerationService);
        var method = type.GetMethod("CleanSqlResponse", BindingFlags.Static | BindingFlags.NonPublic);
        method.Should().NotBeNull();

        Func<object?> act = () => method!.Invoke(null, [content]);

        if (string.IsNullOrWhiteSpace(content) || (!found && !content.Contains(Fence)))
        {
            act.Should().Throw<TargetInvocationException>().WithInnerException<Beacon.Core.Exceptions.AiServiceException>();
            return;
        }

        act().Should().Be(expected);
    }

    // The default prompt's layout: a leading comment block, then bare SQL with SELECT alone on its line.
    private const string CommentedMultiLineReply = "-- assumptions: none\nSELECT\n    a\nFROM t;";

    [Test]
    public async Task Generation_TakesMultiLineSqlAfterTheCommentBlock()
    {
        var provider = ProviderAnswering(CommentedMultiLineReply);

        var result = await new SqlGenerationService().GenerateAsync(
            provider.Object, "TABLE t (a)", "list a", new McpSettingsData(), CancellationToken.None);

        result.Sql.Should().Be("SELECT\n    a\nFROM t;");
    }

    [Test]
    public async Task Repair_TakesMultiLineSqlAfterTheCommentBlock()
    {
        var provider = ProviderAnswering(CommentedMultiLineReply);

        var sql = await new SqlGenerationService().RetryWithErrorAsync(
            provider.Object, "system prompt", "SELECT b FROM t;", "column b does not exist", "TABLE t (a)", null, "list a",
            CancellationToken.None);

        sql.Should().Be("SELECT\n    a\nFROM t;", "a repair in the same layout is used, not dropped as no usable retry");
    }

    [TestCaseSource(nameof(Fixtures))]
    public void TheCleaner_KeepsItsOutputWithoutRefusing(string content, string expected, bool found)
    {
        SqlResponseCleaner.Clean(content, out var foundSql).Should().Be(expected);
        foundSql.Should().Be(found);
    }

    private static Mock<ILlmProvider> ProviderAnswering(string content)
    {
        var provider = new Mock<ILlmProvider>();
        provider
            .Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse { Content = content });

        return provider;
    }
}
