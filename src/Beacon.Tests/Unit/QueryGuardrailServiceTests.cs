using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using NUnit.Framework;
using Beacon.Core.Services.Security;
using Beacon.Core.Services.Validation;

namespace Beacon.Tests.Unit;

[TestFixture]
public class QueryGuardrailServiceTests
{
    private QueryGuardrailService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _service = new QueryGuardrailService();
    }

    [TestCase("SELECT * FROM orders")]
    [TestCase("WITH r AS (SELECT 1) SELECT * FROM r")]
    [TestCase("EXPLAIN SELECT id FROM customers")]
    public void ValidateQuery_ReadOnlySelect_IsValid(string sql)
    {
        var result = _service.ValidateQuery(sql, new QueryGuardrailOptions { ReadOnly = true, DetectPii = false });

        result.IsValid.Should().BeTrue();
        result.Error.Should().BeNull();
    }

    [TestCase("INSERT INTO orders (id) VALUES (1)")]
    [TestCase("UPDATE orders SET status = 'x'")]
    [TestCase("DELETE FROM orders")]
    [TestCase("DROP TABLE orders")]
    [TestCase("TRUNCATE TABLE orders")]
    [TestCase("MERGE INTO t USING s ON t.id = s.id WHEN MATCHED THEN UPDATE SET v = 1")]
    public void ValidateQuery_WriteOperations_AreRejected(string sql)
    {
        var result = _service.ValidateQuery(sql, new QueryGuardrailOptions { ReadOnly = true });

        result.IsValid.Should().BeFalse();
        result.Error.Should().NotBeNullOrWhiteSpace();
    }

    [Test]
    public void ValidateQuery_StackedWriteAfterSelect_IsRejected()
    {
        var result = _service.ValidateQuery("SELECT 1; DROP TABLE orders", new QueryGuardrailOptions { ReadOnly = true });

        result.IsValid.Should().BeFalse();
    }

    [Test]
    public void ValidateQuery_UnclosedCommentBomb_128Kb_ValidatesInUnderOneSecond()
    {
        // 2026-10-08 audit: the comment alternative of the dangerous-pattern regex backtracked super-linearly on
        // an unclosed comment run (16 KB took 1.7 s). Keyword-free, so the regex stage must pass it — quickly.
        var sql = "SELECT 1 " + string.Concat(Enumerable.Repeat("/* ", 128 * 1024 / 3));

        var stopwatch = Stopwatch.StartNew();
        var result = _service.ValidateQuery(sql, new QueryGuardrailOptions { ReadOnly = true, DetectPii = true });
        stopwatch.Stop();

        result.IsValid.Should().BeTrue("the input carries no write keyword; the AST stage rejects the unclosed comment");
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
    }

    // Boundary: everything the regex stage rejected before the ReDoS fix is still rejected — the stacked-statement
    // form (no FROM, so only the stacked alternative sees it) and a write keyword split out of a MySQL executable
    // comment (no write form WriteOperationPattern recognises, so only the comment alternative sees it).
    [Test]
    public void EveryStaticPattern_HasAMatchTimeout()
    {
        // A pattern added later without the timeout argument gets Regex.InfiniteMatchTimeout, and IsMatchFailClosed's
        // backstop silently stops applying to it.
        var patterns = typeof(QueryGuardrailService)
            .GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(x => x.FieldType == typeof(Regex))
            .Select(x => (Name: x.Name, Pattern: (Regex)x.GetValue(null)!))
            .ToList();

        patterns.Should().HaveCountGreaterThanOrEqualTo(5, "the guardrail's own patterns must be found, or this check is vacuous");
        patterns.Should().OnlyContain(
            x => x.Pattern.MatchTimeout != Regex.InfiniteMatchTimeout,
            "every guardrail pattern must be built with a match timeout");
    }

    [TestCase("SELECT 1; DROP TABLE orders")]
    [TestCase("SELECT 1;\n\tDELETE orders")]
    [TestCase("SELECT 1 /*!50000;*/ /*!50000DELETE*/ FROM orders")]
    [TestCase("SELECT 1 /* x */ ; /* y */ DROP TABLE orders")]
    public void ValidateQuery_StackedOrCommentHiddenWrite_IsStillRejected(string sql)
    {
        var result = _service.ValidateQuery(sql, new QueryGuardrailOptions { ReadOnly = true });

        result.IsValid.Should().BeFalse();
        result.Error.Should().NotBeNullOrWhiteSpace();
    }

    [TestCase("SELECT 1;\n\tDELETE orders")]
    [TestCase("SELECT 1 /*!50000;*/ /*!50000DELETE*/ FROM orders")]
    public void ValidateQuery_WriteOnlyTheDangerousPatternSees_IsRejectedAsDangerous(string sql)
    {
        var result = _service.ValidateQuery(sql, new QueryGuardrailOptions { ReadOnly = true });

        result.IsValid.Should().BeFalse();
        result.Error.Should().Be("Query contains potentially dangerous patterns.");
    }

    [Test]
    public void ValidateQuery_CommentHiddenWriteCheck_RejectsExactlyWhatTheFormerAlternativeRejected()
    {
        // The linear rewrite must accept the same language as the dropped super-linear alternative — nothing that
        // was rejected is now admitted, nothing new is rejected. The generated tails hold no whitespace and no `;`,
        // so neither WriteOperationPattern nor the stacked-statement check can fire: the comment check alone decides.
        var former = new Regex(@"/\*.*?(INSERT|UPDATE|DELETE|DROP).*?\*/", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        string[] tokens = ["/*", "*/", "/", "*", "x", "DROP", "delete", "Update", "INSERT", "DEL", "UPD", "é"];
        var random = new Random(20261008);
        var options = new QueryGuardrailOptions { ReadOnly = true, DetectPii = false };

        for (var i = 0; i < 2_000; i++)
        {
            var tail = string.Concat(Enumerable.Range(0, random.Next(1, 24)).Select(_ => tokens[random.Next(tokens.Length)]));
            var sql = "SELECT " + tail;

            _service.ValidateQuery(sql, options).IsValid
                .Should().Be(!former.IsMatch(sql), "input #{0}: {1}", i, sql);
        }
    }

    private static readonly string[] Dialects = ["PostgreSQL", "MySQL", "MSSQL", "AzureSynapse", "Snowflake", "BigQuery", "Databricks", "SQLite"];

    private static IEnumerable<TestCaseData> EveryDialect(params string[] statements)
    {
        foreach (var statement in statements)
        {
            foreach (var dialect in Dialects)
            {
                yield return new TestCaseData(statement, dialect);
            }
        }
    }

    private static QueryGuardrailOptions ReadOnlyIn(string? dialect) => new() { ReadOnly = true, DetectPii = false, Dialect = dialect };

    private static IEnumerable<TestCaseData> WriteWordsInsideStringLiterals() => EveryDialect(
        "SELECT * FROM t WHERE note = 'please delete; drop this'",
        "SELECT id FROM t WHERE comment = 'insert into the queue; update later' AND kind = 'x'",
        "SELECT 'truncate table x' AS a, 'merge into y' AS b, 'exec sp_x' AS c FROM t");

    // Every refusal the guardrail made before literals were masked, in every dialect, and a write beside a literal.
    private static IEnumerable<TestCaseData> WritesOutsideStringLiterals() => EveryDialect(
        "INSERT INTO orders (id) VALUES (1)",
        "UPDATE orders SET status = 'x'",
        "DELETE FROM orders",
        "DROP TABLE orders",
        "TRUNCATE TABLE orders",
        "MERGE INTO t USING s ON t.id = s.id WHEN MATCHED THEN UPDATE SET v = 1",
        "SELECT 1; DROP TABLE orders",
        "SELECT 1;\n\tDELETE orders",
        "SELECT 1 /*!50000;*/ /*!50000DELETE*/ FROM orders",
        "/*!50000DELETE*/ FROM t",
        "SELECT 1 /* x */ ; /* y */ DROP TABLE orders",
        "VALUES (1)",
        "SELECT 'x'; DELETE FROM t",
        "SELECT 'a' AS x; DROP TABLE t; SELECT 'b' AS y",
        "SELECT ''; DELETE FROM t; SELECT ''",
        "SELECT 'note' AS a; UPDATE t SET a = 'b'",
        "SELECT \"x\" AS a; DELETE FROM t",
        "SELECT 'a\\'; DROP TABLE t; --'",
        "SELECT 'a\\'; DROP TABLE t; SELECT '",
        "SELECT \"a\\\"; DROP TABLE t; SELECT \"",
        "SELECT 'unclosed; drop table t",
        "SELECT '\U0001F600 please'; DELETE FROM t; SELECT 'x'",
        "SELECT 1 /*+ it's */ ; DELETE FROM t ; SELECT 'x'",
        "SELECT 0x44; DROP TABLE t");

    // D1: a write keyword or a semicolon inside a string literal is a value, not a statement.
    [TestCaseSource(nameof(WriteWordsInsideStringLiterals))]
    public void ValidateQuery_WriteWordsInsideAStringLiteral_PassTheRegexStage(string sql, string dialect)
    {
        var result = _service.ValidateQuery(sql, ReadOnlyIn(dialect));

        result.IsValid.Should().BeTrue(result.Error);
    }

    [TestCaseSource(nameof(WritesOutsideStringLiterals))]
    public void ValidateQuery_AWriteOutsideAStringLiteral_IsStillRefused(string sql, string dialect)
    {
        var result = _service.ValidateQuery(sql, ReadOnlyIn(dialect));

        result.IsValid.Should().BeFalse($"{dialect} must still refuse it");
        result.Error.Should().NotBeNullOrWhiteSpace();
    }

    // Each engine's own literal forms: dollar quotes, N'…', E'…', doubled quotes, backslash escapes, triple quotes, raw and
    // byte strings, double-quoted strings.
    [TestCase("SELECT $$; DELETE FROM t$$ AS note", "PostgreSQL")]
    [TestCase("SELECT $body$ drop table t; $body$ AS note", "PostgreSQL")]
    [TestCase("SELECT 'it''s; drop table t' AS note", "PostgreSQL")]
    [TestCase("SELECT N'please delete from t; drop it' AS note", "MSSQL")]
    [TestCase("SELECT 'it''s; drop table t' AS note", "MSSQL")]
    [TestCase("SELECT N'please delete from t; drop it' AS note", "AzureSynapse")]
    [TestCase("SELECT \"please delete from t; drop it\" AS note", "MySQL")]
    [TestCase("SELECT 'a\\nb; drop table t' AS note", "MySQL")]
    [TestCase("SELECT 'it''s; drop table t' AS note", "MySQL")]
    [TestCase("SELECT \"it\"\"s; drop table t\" AS note", "MySQL")]
    [TestCase("SELECT \"please delete from t; drop it\" AS note", "BigQuery")]
    [TestCase("SELECT '''update t set a = 1; drop table t''' AS note", "BigQuery")]
    [TestCase("SELECT '''a' ; DROP TABLE t ; SELECT 'x''' AS note", "BigQuery")]
    [TestCase("SELECT r'delete from t; \\d' AS note", "BigQuery")]
    [TestCase("SELECT b'drop table t' AS note", "BigQuery")]
    [TestCase("SELECT 'a\\nb; drop table t' AS note", "BigQuery")]
    [TestCase("SELECT $$; delete from t$$ AS note", "Snowflake")]
    [TestCase("SELECT 'it''s; drop table t' AS note", "Snowflake")]
    [TestCase("SELECT \"delete from t; drop it\" AS note", "Databricks")]
    [TestCase("SELECT 'a\\nb; drop table t' AS note", "Databricks")]
    [TestCase("SELECT 'it''s; drop table t' AS note", "SQLite")]
    [TestCase("SELECT o.id, o.total::numeric(10,2) AS t, COUNT(*) FROM orders o WHERE o.note = 'please delete; drop' AND o.created_time >= $1 GROUP BY 1 ORDER BY 2 DESC", "PostgreSQL")]
    [TestCase("SELECT TOP 5 [o].[id] FROM dbo.orders AS o WHERE o.note = N'please delete; drop' AND o.a = @p1 AND o.b >= 0x1F", "MSSQL")]
    [TestCase("SELECT `o`.`id` FROM orders o WHERE o.note = 'please delete; drop' AND o.a = ? LIMIT 10", "MySQL")]
    [TestCase("SELECT id, v:a::string FROM orders WHERE note = 'please delete; drop' AND a = :p", "Snowflake")]
    public void ValidateQuery_WriteWordsInsideAnEnginesOwnLiteralForm_PassTheRegexStage(string sql, string dialect)
    {
        var result = _service.ValidateQuery(sql, ReadOnlyIn(dialect));

        result.IsValid.Should().BeTrue(result.Error);
    }

    // The neighbours: a literal form the engine does not have (dollar quotes outside PostgreSQL and Snowflake, a tag on
    // Snowflake, triple quotes outside BigQuery, a doubled quote where the engine does not double quotes), a `$` that belongs
    // to a name, a quoted name, and SQL that cannot be read (unknown dialect, none, a surrogate pair, a PostgreSQL E'…'
    // string, after which the tokenizer misplaces the next tokens) are judged as written.
    [TestCase("SELECT $$; DROP TABLE t; $$ AS a", "MSSQL")]
    [TestCase("SELECT $$; DROP TABLE t; $$ AS a", "AzureSynapse")]
    [TestCase("SELECT $$; DROP TABLE t; $$ AS a", "MySQL")]
    [TestCase("SELECT $$; DROP TABLE t; $$ AS a", "BigQuery")]
    [TestCase("SELECT $$; DROP TABLE t; $$ AS a", "Databricks")]
    [TestCase("SELECT $$; DROP TABLE t; $$ AS a", "SQLite")]
    [TestCase("SELECT $t$; DROP TABLE t; $t$ AS a", "Snowflake")]
    [TestCase("SELECT a$x$ ; DROP TABLE t; $x$ AS b", "PostgreSQL")]
    [TestCase("SELECT a$x$ ; DROP TABLE t; $x$ AS b", "BigQuery")]
    [TestCase("SELECT a$x$ ; DROP TABLE t; $x$ AS b", "SQLite")]
    [TestCase("SELECT '''a' ; DROP TABLE t ; SELECT 'x''' AS note", "PostgreSQL")]
    [TestCase("SELECT '''a' ; DROP TABLE t ; SELECT 'x''' AS note", "MySQL")]
    [TestCase("SELECT '''a' ; DROP TABLE t ; SELECT 'x''' AS note", "Databricks")]
    [TestCase("SELECT 'it''s; drop table t' AS note", "BigQuery")]
    [TestCase("SELECT 'it''s; drop table t' AS note", "Databricks")]
    [TestCase("SELECT \"drop table t\" FROM t", "PostgreSQL")]
    [TestCase("SELECT [delete from x] FROM t", "MSSQL")]
    [TestCase("SELECT `delete from x` FROM t", "MySQL")]
    [TestCase("SELECT * FROM t WHERE note = 'please delete; drop this'", "Oracle")]
    [TestCase("SELECT * FROM t WHERE note = 'please delete; drop this'", null)]
    [TestCase("SELECT * FROM t WHERE note = '\U0001F600 please delete; drop this'", "PostgreSQL")]
    [TestCase("SELECT E'line\\none; drop table t' AS note", "PostgreSQL")]
    public void ValidateQuery_SqlTheMaskCannotRead_IsJudgedAsWritten(string sql, string? dialect)
    {
        var result = _service.ValidateQuery(sql, ReadOnlyIn(dialect));

        result.IsValid.Should().BeFalse();
    }

    [TestCase("SELECT 'a;b', \"c;d\" FROM t /*+ it's */ WHERE x = N'drop'", "MSSQL", "SELECT '   ', \"c;d\" FROM t /*+ it's */ WHERE x = N'    '")]
    [TestCase("SELECT $q$a;b$q$, 'it''s', X'41' -- it's\nFROM t", "PostgreSQL", "SELECT $q$   $q$, '     ', X'  ' -- it's\nFROM t")]
    [TestCase("SELECT '''a'b''', r\"x;y\", `a;b` FROM t # it's", "BigQuery", "SELECT '''   ''', r\"   \", `a;b` FROM t # it's")]
    [TestCase("SELECT \"a\"\"b\", 'c' FROM t /*!50000 it's */", "SQLite", "SELECT \"a\"\"b\", ' ' FROM t /*!50000 it's */")]
    public void TryMaskStringLiterals_BlanksOnlyTheTextInsideLiterals(string sql, string dialect, string expected)
    {
        SqlCommentStripper.TryMaskStringLiterals(sql, dialect, out var masked).Should().BeTrue();
        masked.Should().Be(expected);
    }

    [TestCase("SELECT 'a'", null)]
    [TestCase("SELECT 'a'", "Oracle")]
    [TestCase("SELECT 'never closed", "PostgreSQL")]
    [TestCase("SELECT 'a\\'", "MySQL")]
    [TestCase("SELECT 1 /*!50000 DELETE */ FROM t", "MySQL")]
    [TestCase("SELECT $$x$$", "MSSQL")]
    [TestCase("SELECT 'a''b'", "BigQuery")]
    [TestCase("SELECT '\U0001F600'", "PostgreSQL")]
    [TestCase("SELECT E'x' AS a", "PostgreSQL")]
    public void TryMaskStringLiterals_SqlItCannotRead_SaysSo(string sql, string? dialect)
    {
        SqlCommentStripper.TryMaskStringLiterals(sql, dialect, out var masked).Should().BeFalse();
        masked.Should().BeNull();
    }

    [Test]
    public void IsMatchFailClosed_PatternThatTimesOut_ReturnsTrue()
    {
        // Catastrophic backtracking under a 1 ms budget: the seam every guardrail match goes through must read a
        // timeout as "dangerous", never as a pass (§1.5 fail closed).
        var catastrophic = new Regex(@"^(a+)+$", RegexOptions.None, TimeSpan.FromMilliseconds(1));

        QueryGuardrailService.IsMatchFailClosed(catastrophic, new string('a', 64) + "!").Should().BeTrue();
    }

    [Test]
    public void IsMatchFailClosed_PatternThatCompletes_ReturnsTheMatchResult()
    {
        var pattern = new Regex(@"\bDROP\b", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));

        QueryGuardrailService.IsMatchFailClosed(pattern, "SELECT 1").Should().BeFalse();
        QueryGuardrailService.IsMatchFailClosed(pattern, "drop table x").Should().BeTrue();
    }

    [Test]
    public void ValidateQuery_NonSelectStart_IsRejected()
    {
        var result = _service.ValidateQuery("VALUES (1)", new QueryGuardrailOptions { ReadOnly = true });

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("SELECT");
    }

    [Test]
    public void ValidateQuery_WriteAllowed_WhenReadOnlyDisabled()
    {
        var result = _service.ValidateQuery("UPDATE orders SET status = 'x'", new QueryGuardrailOptions { ReadOnly = false, DetectPii = false });

        result.IsValid.Should().BeTrue();
    }

    [Test]
    public void ValidateQuery_EmptySql_IsRejected()
    {
        var result = _service.ValidateQuery("   ");

        result.IsValid.Should().BeFalse();
    }

    [Test]
    public void ValidateQuery_DetectsKnownPiiColumns()
    {
        var result = _service.ValidateQuery("SELECT email, ssn, name FROM customers", new QueryGuardrailOptions { ReadOnly = true, DetectPii = true });

        result.IsValid.Should().BeTrue();
        result.PiiColumns.Should().Contain("email");
        result.PiiColumns.Should().Contain("ssn");
        result.PiiColumns.Should().NotContain("name");
    }

    [Test]
    public void ValidateQuery_DetectsCustomPiiPattern()
    {
        var options = new QueryGuardrailOptions
        {
            ReadOnly = true,
            DetectPii = true,
            CustomPiiPatterns = ["customer_secret"]
        };

        var result = _service.ValidateQuery("SELECT customer_secret FROM accounts", options);

        result.PiiColumns.Should().Contain("customer_secret");
    }

    // An invalid stored pattern cannot be evaluated: the query is refused (fail closed), naming the pattern by position.
    [Test]
    public void ValidateQuery_InvalidCustomPiiPattern_RefusesTheQuery()
    {
        var options = new QueryGuardrailOptions
        {
            ReadOnly = true,
            DetectPii = true,
            CustomPiiPatterns = ["customer_secret", "("]
        };

        var result = _service.ValidateQuery("SELECT id FROM orders", options);

        result.IsValid.Should().BeFalse();
        result.Error.Should().Be(QueryGuardrailService.CustomPatternNotEvaluatedMessage(2));
        result.Error.Should().NotContain("(").And.NotContain("orders");
    }

    // A pattern only the backtracking engine can run (a lookahead) that does not finish within its timeout refuses the
    // query instead of letting it through unmasked.
    [Test]
    public void ValidateQuery_CustomPiiPatternThatTimesOut_RefusesTheQuery()
    {
        var options = new QueryGuardrailOptions
        {
            ReadOnly = true,
            DetectPii = true,
            CustomPiiPatterns = ["(a+)+(?=b)"]
        };

        var result = _service.ValidateQuery($"SELECT b, '{new string('a', 5000)}!' AS note FROM orders", options);

        result.IsValid.Should().BeFalse();
        result.Error.Should().Be(QueryGuardrailService.CustomPatternNotEvaluatedMessage(1));
    }

    // With PII detection off the custom patterns are not run, so one that cannot be evaluated refuses nothing.
    [Test]
    public void ValidateQuery_InvalidCustomPiiPattern_WithPiiDetectionOff_DoesNotRefuse()
    {
        var options = new QueryGuardrailOptions
        {
            ReadOnly = true,
            DetectPii = false,
            CustomPiiPatterns = ["("]
        };

        var result = _service.ValidateQuery("SELECT id FROM orders", options);

        result.IsValid.Should().BeTrue(result.Error);
    }

    // A stored pattern only the backtracking engine can build (a lookahead) still runs there, and matches as before, over
    // the query text and over a column name alike.
    [Test]
    public void ACustomPiiPatternWithALookahead_RunsOnTheBacktrackingEngine_AndStillMatches()
    {
        var options = new QueryGuardrailOptions
        {
            ReadOnly = true,
            DetectPii = true,
            CustomPiiPatterns = ["loyalty(?=_tier)"]
        };

        var result = _service.ValidateQuery("SELECT loyalty_tier, loyalty_points FROM orders", options);

        result.IsValid.Should().BeTrue(result.Error);
        result.PiiColumns.Should().Equal("loyalty");
        _service.IsPiiColumn("loyalty_tier", ["loyalty(?=_tier)"]).Should().BeTrue();
        _service.IsPiiColumn("loyalty_points", ["loyalty(?=_tier)"]).Should().BeFalse();
        CustomPiiPattern.Get("loyalty(?=_tier)").Options.Should().NotHaveFlag(RegexOptions.NonBacktracking);
        CustomPiiPattern.Get("card_[0-9]+").Options.Should().HaveFlag(RegexOptions.NonBacktracking);
    }

    // One regex per pattern text, built once: the query check and the column check share it.
    [Test]
    public void ACustomPiiPattern_IsBuiltOnce_AndCachedByItsText()
    {
        var first = CustomPiiPattern.Get("loyalty_[0-9]+");

        CustomPiiPattern.Get("loyalty_[0-9]+").Should().BeSameAs(first);
    }

    // A nested quantifier the linear-time engine can run finishes at once over a long literal, and matches as before.
    [Test]
    public void ValidateQuery_NestedQuantifierPattern_RunsInLinearTime_AndStillMatches()
    {
        var options = new QueryGuardrailOptions
        {
            ReadOnly = true,
            DetectPii = true,
            CustomPiiPatterns = ["(a+)+$", "card_[0-9]+"]
        };
        var stopwatch = Stopwatch.StartNew();

        var result = _service.ValidateQuery($"SELECT card_42, '{new string('a', 50_000)}!' AS note FROM orders", options);

        stopwatch.Stop();
        result.IsValid.Should().BeTrue(result.Error);
        result.PiiColumns.Should().Equal("card_42");
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
    }

    [TestCase("email", true)]
    [TestCase("user_password", true)]
    [TestCase("credit_card", true)]
    [TestCase("display_name", false)]
    [TestCase("order_total", false)]
    public void IsPiiColumn_MatchesKnownPatterns(string column, bool expected)
    {
        _service.IsPiiColumn(column).Should().Be(expected);
    }

    // A key column whose name only starts with a contact word holds the referenced row's id, not the value.
    [TestCase("address_id")]
    [TestCase("home_address_id")]
    [TestCase("zip_code_id")]
    [TestCase("postal_code_id")]
    [TestCase("phone_id")]
    [TestCase("GsmId")]
    [TestCase("SettingsMode")]
    [TestCase("HoldingsMarketValue")]
    [TestCase("savingsmaturity")]
    [TestCase("AddressId")]
    [TestCase("AddressID")]
    [TestCase("address_ids")]
    public void IsPiiColumn_KeyColumnNamedAfterAContactWord_IsNotPii(string column)
    {
        _service.IsPiiColumn(column).Should().BeFalse();
    }

    [TestCase("address")]
    [TestCase("home_address")]
    [TestCase("email_address")]
    [TestCase("zip_code")]
    [TestCase("zipcode")]
    [TestCase("postal_code")]
    [TestCase("ip_address")]
    [TestCase("phone_number")]
    [TestCase("Phone")]
    [TestCase("PhoneNo")]
    [TestCase("GsmNumber")]
    [TestCase("gsm")]
    [TestCase("GSM")]
    [TestCase("customer_gsm")]
    [TestCase("CustomerGsm")]
    [TestCase("address_identifier")]
    [TestCase("address_idx")]
    [TestCase("email_id")]
    [TestCase("tax_id")]
    [TestCase("national_id")]
    [TestCase("email_address_id")]
    public void IsPiiColumn_ContactValueColumn_IsStillPii(string column)
    {
        _service.IsPiiColumn(column).Should().BeTrue();
    }

    [TestCase("SELECT address_id, zip_code_id FROM orders", "MSSQL")]
    [TestCase("SELECT o.address_id FROM orders o", "PostgreSQL")]
    public void ValidateQuery_KeyColumnNamedAfterAContactWord_IsNotDetected(string sql, string dialect)
    {
        var result = _service.ValidateQuery(sql, new QueryGuardrailOptions { ReadOnly = true, DetectPii = true, Dialect = dialect });

        result.PiiColumns.Should().BeNullOrEmpty();
    }

    [TestCase("SELECT address_id, home_address FROM orders", "MSSQL")]
    [TestCase("SELECT o.address_id, o.zip_code FROM orders o", "PostgreSQL")]
    public void ValidateQuery_ContactValueBesideAKeyColumn_IsDetected(string sql, string dialect)
    {
        var result = _service.ValidateQuery(sql, new QueryGuardrailOptions { ReadOnly = true, DetectPii = true, Dialect = dialect });

        result.PiiColumns.Should().ContainSingle();
    }

    [Test]
    public void IsPiiColumn_HonorsCustomPatterns()
    {
        _service.IsPiiColumn("loyalty_pin", ["loyalty_pin"]).Should().BeTrue();
    }

    [Test]
    public void MaskPiiValues_MasksOnlyPiiColumns()
    {
        var row = new Dictionary<string, object?>
        {
            ["email"] = "alice@example.com",
            ["name"] = "Alice"
        };

        var masked = _service.MaskPiiValues(row, ["email"]);

        masked["email"].Should().NotBe("alice@example.com");
        masked["email"]!.ToString().Should().Contain("***");
        masked["name"].Should().Be("Alice");
    }

    [Test]
    public void MaskPiiValues_ValueAlreadyMaskedInFull_StaysAsItIs()
    {
        var row = new Dictionary<string, object?> { ["ref_code"] = "***", ["email"] = "alice@example.com" };

        var masked = _service.MaskPiiValues(row, ["ref_code", "email"]);

        masked["ref_code"].Should().Be("***");
        masked["email"].Should().Be("a***m");
    }
}
