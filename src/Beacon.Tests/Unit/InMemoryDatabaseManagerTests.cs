using System.Diagnostics;
using Dapper;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using SQLitePCL;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.Services;
using Beacon.Core.Services.Validation;

namespace Beacon.Tests.Unit;

/// <summary>
/// The in-memory SQLite join store must stop a running statement when its timeout or the caller's token fires.
/// Microsoft.Data.Sqlite only checks the token before a statement starts and ignores CommandTimeout for a running
/// one, so without an interrupt a runaway join holds the thread until it finishes.
/// It also runs stored final-query SQL, so it is read-only at the engine: once a query runs, a SQLite authorizer
/// lets only reads compile, SQLite's own tokenizer must find exactly one statement, and a nested block comment —
/// which SQLite and the AST gate's parser end in different places — is refused before anything is parsed. A paged
/// read gates the original statement itself — not only the page/count rewrites, which fall back to streaming the
/// original. Loading is guarded too: result-column names are caller-controlled, so they load as quoted identifiers
/// with positional parameters, one statement per command, under a load-only authorizer from construction.
/// </summary>
[TestFixture]
public class InMemoryDatabaseManagerTests
{
    // Counts to 100M one row at a time — tens of seconds of CPU, far past every deadline below.
    private const int TimeoutSeconds = 30;

    private const int MaxRows = 1000;

    private const string RunawayQuery = "WITH RECURSIVE r(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM r WHERE i < 100000000) SELECT COUNT(*) FROM r";

    // A nested block comment, which SqlParserCS and SQLite end in different places. The AST gate refuses it, and the
    // store must refuse it on its own too when handed the text directly.
    private const string NestedCommentSmuggle = "SELECT * FROM [result1] /* /* */ ; CREATE TABLE smuggled(x); -- */";

    private static readonly SqlReadOnlyAstValidator Validator = new(NullLogger<SqlReadOnlyAstValidator>.Instance);

    // Test-only, for reading back state the store's own authorizers refuse to show (they deny every PRAGMA).
    private static readonly delegate_authorizer AllowEverything = (_, _, _, _, _, _) => raw.SQLITE_OK;

    // The read is held to its byte budget: each row costs its overhead and its values (an integer 16 bytes), so 100,000
    // rows pass a 10,000-byte budget long before the end, and the read fails naming the limit; a small result passes.
    [Test]
    public async Task ExecuteQueryAsync_AResultPastTheByteBudget_Fails_NamingTheLimit()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance) { MaxResultBytes = 10_000 };

        var act = () => manager.ExecuteQueryAsync(
            "WITH RECURSIVE r(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM r WHERE i < 100000) SELECT i FROM r",
            TimeoutSeconds,
            int.MaxValue,
            CancellationToken.None);

        await act.Should().ThrowAsync<Beacon.Core.Services.Providers.ResultTooLargeException>()
            .WithMessage("The result is larger than the 10000-byte limit (Beacon:Query:MaxResultBytes); select fewer columns or rows.");
    }

    [Test]
    public async Task ExecuteQueryAsync_AResultWithinTheByteBudget_IsReadWhole()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance) { MaxResultBytes = 10_000 };

        var (results, _, timedOut) = await manager.ExecuteQueryAsync(
            "WITH RECURSIVE r(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM r WHERE i < 100) SELECT i FROM r",
            TimeoutSeconds,
            MaxRows,
            CancellationToken.None);

        timedOut.Should().BeFalse();
        results.Should().HaveCount(100);
    }

    [Test]
    public async Task ExecuteQueryAsync_Attach_IsRefusedByTheEngine()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        var act = () => manager.ExecuteQueryAsync("ATTACH DATABASE ':memory:' AS x", TimeoutSeconds, MaxRows, CancellationToken.None);

        await act.Should().ThrowAsync<SqliteException>()
            .Where(x => x.SqliteErrorCode == raw.SQLITE_AUTH, "the read-only authorizer refuses ATTACH while it compiles");
    }

    // ATTACH and VACUUM INTO both create a file on the host. The authorizers refuse them while tables load and after; the
    // engine's own attached-database limit (zero) refuses them as well, with every authorizer lifted.
    [TestCase("ATTACH DATABASE '{0}' AS x")]
    [TestCase("VACUUM INTO '{0}'")]
    public async Task FileCreatingStatements_AreRefusedInEveryPhase_AndByTheEngineLimitAlone(string template)
    {
        var path = Path.Combine(Path.GetTempPath(), $"beacon-join-store-{Guid.NewGuid():N}.db");
        var sql = string.Format(System.Globalization.CultureInfo.InvariantCulture, template, path);
        try
        {
            using var manager = await ManagerWithPeople();
            Run(manager, sql).Should().Be(raw.SQLITE_AUTH, "the load authorizer refuses it (VACUUM INTO asks when it runs)");

            var act = () => manager.ExecuteQueryAsync(sql, TimeoutSeconds, MaxRows, CancellationToken.None);
            await act.Should().ThrowAsync<SqliteException>()
                .Where(x => x.SqliteErrorCode == raw.SQLITE_AUTH, "the read-only authorizer refuses it");

            raw.sqlite3_set_authorizer(manager.Handle, AllowEverything, null);
            Run(manager, sql).Should().Be(raw.SQLITE_ERROR, "zero attachable databases leaves no room for the file");

            File.Exists(path).Should().BeFalse();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void NestedCommentSmuggle_IsRejectedByTheAstGate()
    {
        Validator.Validate(NestedCommentSmuggle, nameof(DatabaseEngineType.SQLite))
            .Should()
            .StartWith("Nested block comments are not allowed");
    }

    [Test]
    public async Task ExecuteQueryAsync_NestedCommentSmuggle_IsRejectedAndNeverRuns()
    {
        using var manager = await ManagerWithPeople();

        var act = () => manager.ExecuteQueryAsync(NestedCommentSmuggle, TimeoutSeconds, MaxRows, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Nested block comments*");
        manager.AnalyzeDatabase().Tables.Should().NotContainKey("smuggled", "the smuggled statement must never reach SQLite");
    }

    [Test]
    public async Task ExecutePagedAsync_NestedCommentSmuggle_IsRejectedAndNeverRuns()
    {
        using var manager = await ManagerWithPeople();

        var act = () => manager.ExecutePagedAsync(
            NestedCommentSmuggle,
            new Paging(),
            x => Validator.Validate(x, nameof(DatabaseEngineType.SQLite)),
            TimeoutSeconds,
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Nested block comments*");
        manager.AnalyzeDatabase().Tables.Should().NotContainKey("smuggled", "the smuggled statement must never reach SQLite");
    }

    [Test]
    public async Task ExecuteQueryAsync_TrailingStatement_IsRejectedBySqliteTokenizerAndNeverRuns()
    {
        using var manager = await ManagerWithPeople();

        var act = () => manager.ExecuteQueryAsync("SELECT * FROM [result1]; CREATE TABLE smuggled(x)", TimeoutSeconds, MaxRows, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*single SQL statement*");
        manager.AnalyzeDatabase().Tables.Should().NotContainKey("smuggled");
    }

    [Test]
    public async Task ExecuteQueryAsync_TwoSelects_AreRejected()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        var act = () => manager.ExecuteQueryAsync("SELECT 1; SELECT 2", TimeoutSeconds, MaxRows, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*single SQL statement*");
    }

    [Test]
    public async Task ExecutePagedAsync_TrailingStatement_IsRejectedBySqliteTokenizerAndNeverRuns()
    {
        using var manager = await ManagerWithPeople();

        // The gate is a stand-in that approves everything, so only the engine check stands between the two.
        var act = () => manager.ExecutePagedAsync(
            "SELECT * FROM [result1]; CREATE TABLE smuggled(x)",
            new Paging(),
            _ => null,
            TimeoutSeconds,
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*single SQL statement*");
        manager.AnalyzeDatabase().Tables.Should().NotContainKey("smuggled");
    }

    [Test]
    public async Task ExecuteQueryAsync_TrailingSemicolonAndComment_StillRuns()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        var (results, _, _) = await manager.ExecuteQueryAsync("SELECT 41 + 1 AS answer; -- the answer\n /* done */ ;", TimeoutSeconds, MaxRows, CancellationToken.None);

        results.Should().ContainSingle()
            .Which["answer"].Should().Be(42L);
    }

    [TestCase("CREATE TABLE smuggled(x)")]
    [TestCase("INSERT INTO result1 (id) VALUES (99)")]
    [TestCase("PRAGMA user_version = 7")]
    [TestCase("BEGIN TRANSACTION")]
    public async Task ExecuteQueryAsync_NonReadStatement_IsRefusedByTheAuthorizer(string sql)
    {
        using var manager = await ManagerWithPeople();

        var act = () => manager.ExecuteQueryAsync(sql, TimeoutSeconds, MaxRows, CancellationToken.None);

        await act.Should().ThrowAsync<SqliteException>()
            .Where(x => x.SqliteErrorCode == raw.SQLITE_AUTH);
        manager.AnalyzeDatabase().Tables.Should().NotContainKey("smuggled");
        manager.AnalyzeDatabase().Tables["result1"].RowCount.Should().Be(3, "nothing may be written");
    }

    [Test]
    public async Task CreateTableFromResults_AfterAQueryRan_IsRefused()
    {
        using var manager = await ManagerWithPeople();
        await manager.ExecuteQueryAsync("SELECT 1", TimeoutSeconds, MaxRows, CancellationToken.None);

        var act = () => manager.CreateTableFromResults("result2", People(), Project());

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*read-only*");
    }

    [Test]
    public async Task ExecuteQueryAsync_JoinCteAndWindowFunction_RunUnderTheReadOnlyAuthorizer()
    {
        using var manager = await ManagerWithPeople();
        await manager.CreateTableFromResults(
            "result2",
            [
                new Dictionary<string, object?> { ["person_id"] = 1L, ["total"] = 10L },
                new Dictionary<string, object?> { ["person_id"] = 1L, ["total"] = 15L },
                new Dictionary<string, object?> { ["person_id"] = 2L, ["total"] = 40L }
            ],
            Project());

        var (results, _, _) = await manager.ExecuteQueryAsync("""
            WITH totals AS (SELECT person_id, SUM(total) AS total FROM [result2] GROUP BY person_id)
            SELECT p.id, t.total, ROW_NUMBER() OVER (ORDER BY t.total DESC) AS position
            FROM [result1] p
            JOIN totals t ON t.person_id = p.id
            ORDER BY position
            """, TimeoutSeconds, MaxRows, CancellationToken.None);

        results.Select(x => (x["id"], x["total"], x["position"])).Should().Equal((2L, 40L, 1L), (1L, 25L, 2L));

        var analysis = manager.AnalyzeDatabase();
        analysis.Tables["result1"].ColumnCount.Should().Be(1, "the analysis still reads the schema once the store is read-only");
        analysis.Tables["result2"].ColumnCount.Should().Be(2);
        analysis.TotalRows.Should().Be(6);
    }

    [Test]
    public async Task ExecutePagedAsync_CteUnderTheReadOnlyAuthorizer_PagesAndCounts()
    {
        using var manager = await ManagerWithPeople();

        var page = await manager.ExecutePagedAsync(
            "WITH ranked AS (SELECT id, ROW_NUMBER() OVER (ORDER BY id DESC) AS position FROM [result1]) SELECT id, position FROM ranked",
            new Paging { PageSize = 2, Sort = "id" },
            x => Validator.Validate(x, nameof(DatabaseEngineType.SQLite)),
            TimeoutSeconds,
            CancellationToken.None);

        page.TotalCount.Should().Be(3);
        page.Rows.Select(x => Convert.ToInt64(x["id"])).Should().Equal(1L, 2L);
    }

    [TestCase("SELECT * FROM [result1] /* /* */ ; PRAGMA user_version=7; -- */", true)]
    [TestCase("SELECT 1 /* a /*/ ; SELECT 2 -- */ */", true)]
    [TestCase("SELECT 1 /* outer /* inner */", true)]
    [TestCase("SELECT 1 /* plain */ FROM [result1] /**/", false)]
    [TestCase("SELECT '/*' AS a, \"/* b\" AS b FROM [c/*] -- /* line\n/* fine */", false)]
    [TestCase("SELECT 'it''s /*' AS a /* x */", false)]
    [TestCase("SELECT `/*` FROM t /* x */", false)]
    public void HasNestedBlockComment_LexesLikeSqlite(string sql, bool expected)
    {
        InMemoryDatabaseManager.HasNestedBlockComment(sql).Should().Be(expected);
    }

    [Test]
    public async Task ExecutePagedAsync_RejectedStatement_ThrowsAndNeverRunsIt()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        var act = () => manager.ExecutePagedAsync(
            "CREATE TABLE t(x)",
            new Paging(),
            x => Validator.Validate(x, nameof(DatabaseEngineType.SQLite)),
            TimeoutSeconds,
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        manager.AnalyzeDatabase().Tables.Should().NotContainKey("t", "the rejected statement must never reach SQLite");
    }

    [Test]
    public async Task ExecutePagedAsync_ApprovedSelect_GatesTheOriginalAndItsRewritesThenPages()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);
        await manager.CreateTableFromResults(
            "people",
            Enumerable.Range(1, 5)
                .Select(x => (IDictionary<string, object?>)new Dictionary<string, object?> { ["id"] = (long)x })
                .ToList(),
            Project());
        var validated = new List<string>();

        var page = await manager.ExecutePagedAsync(
            "SELECT id FROM people",
            new Paging { PageSize = 2, Sort = "id" },
            x =>
            {
                validated.Add(x);
                return Validator.Validate(x, nameof(DatabaseEngineType.SQLite));
            },
            TimeoutSeconds,
            CancellationToken.None);

        validated[0].Should().Be("SELECT id FROM people", "the original statement is gated before anything runs");
        validated.Should().HaveCountGreaterThan(1, "the page and count rewrites pass the same gate");
        page.TotalCount.Should().Be(5);
        page.Rows.Select(x => Convert.ToInt64(x["id"])).Should().Equal(1L, 2L);
    }

    [Test]
    public async Task ExecuteQueryAsync_RunawayQuery_TimesOutAtTheDeadline()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);
        var stopwatch = Stopwatch.StartNew();

        var (results, _, timedOut) = await manager.ExecuteQueryAsync(RunawayQuery, timeoutSeconds: 1, MaxRows, CancellationToken.None);

        timedOut.Should().BeTrue();
        results.Should().BeEmpty();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task ExecuteQueryAsync_CallerCancels_ThrowsAndConnectionStaysUsable()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var stopwatch = Stopwatch.StartNew();

        var act = () => manager.ExecuteQueryAsync(RunawayQuery, timeoutSeconds: 30, MaxRows, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));

        var (results, _, timedOut) = await manager.ExecuteQueryAsync("SELECT 41 + 1 AS answer", timeoutSeconds: 5, MaxRows, CancellationToken.None);

        timedOut.Should().BeFalse();
        results.Should().ContainSingle()
            .Which["answer"].Should().Be(42L);
    }

    [Test]
    public async Task ExecuteQueryAsync_ResultAboveTheRowCap_StopsReadingAtTheCap()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);
        var stopwatch = Stopwatch.StartNew();

        // Produces rows without end: only the reader's cap stops it.
        var (results, _, timedOut) = await manager.ExecuteQueryAsync(
            "WITH RECURSIVE r(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM r) SELECT i FROM r",
            timeoutSeconds: 30,
            maxRows: 6,
            CancellationToken.None);

        timedOut.Should().BeFalse();
        results.Select(x => x["i"]).Should().Equal(1L, 2L, 3L, 4L, 5L, 6L);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task ExecutePagedAsync_RunawayQuery_TimesOutAtTheDeadline()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);
        var stopwatch = Stopwatch.StartNew();

        var act = () => manager.ExecutePagedAsync(
            RunawayQuery,
            new Paging(),
            x => Validator.Validate(x, nameof(DatabaseEngineType.SQLite)),
            timeoutSeconds: 1,
            CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task ExecutePagedAsync_CallerCancels_ThrowsAndConnectionStaysUsable()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var stopwatch = Stopwatch.StartNew();

        var act = () => manager.ExecutePagedAsync(
            RunawayQuery,
            new Paging(),
            x => Validator.Validate(x, nameof(DatabaseEngineType.SQLite)),
            timeoutSeconds: 30,
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));

        var page = await manager.ExecutePagedAsync(
            "SELECT 41 + 1 AS answer",
            new Paging(),
            x => Validator.Validate(x, nameof(DatabaseEngineType.SQLite)),
            TimeoutSeconds,
            CancellationToken.None);

        page.Rows.Should().ContainSingle()
            .Which["answer"].Should().Be(42L);
    }

    // The page and count statements run one after the other under one deadline. A deadline that passes while neither runs
    // interrupts nothing, so the next statement must refuse to start on the cancelled token instead of running unbounded.
    [Test]
    public async Task ExecutePagedAsync_TokenCancelledBeforeAStatementStarts_StopsIt()
    {
        using var manager = await ManagerWithPeople();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => manager.ExecutePagedAsync(
            "SELECT * FROM [result1]",
            new Paging { PageSize = 2, Sort = "id" },
            x => Validator.Validate(x, nameof(DatabaseEngineType.SQLite)),
            TimeoutSeconds,
            cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();

        // What the store relies on: Microsoft.Data.Sqlite refuses to start a command on a cancelled token by itself, with
        // no interrupt involved.
        await using var plain = new SqliteConnection("Data Source=:memory:");
        await plain.OpenAsync();
        var start = () => plain.QueryAsync(new CommandDefinition("SELECT 1", cancellationToken: cancelled.Token));
        await start.Should().ThrowAsync<OperationCanceledException>();
    }

    // A token that fires while the last row under the cap is being produced must count: the run is cancelled, never
    // returned as a success. (The runner also checks the tokens once the read ends, for a token that fires between the
    // last read and the cap check; that window cannot be hit deterministically from a test.)
    [Test]
    public async Task ExecuteQueryAsync_CallerCancelsWhileTheLastRowIsComputed_ThrowsInsteadOfReturningRows()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);
        using var cancellation = new CancellationTokenSource();
        raw.sqlite3_create_function(manager.Handle, "cancel_caller", 0, raw.SQLITE_UTF8, null, (context, _, _) =>
        {
            cancellation.Cancel();
            raw.sqlite3_result_int(context, 1);
        });

        var act = () => manager.ExecuteQueryAsync("SELECT cancel_caller() AS stopped", TimeoutSeconds, 1, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

#pragma warning disable CS0618 // The obsolete overloads stay for hosts built against the earlier signatures.
    [Test]
    public async Task ExecuteQueryAsync_ObsoleteOverload_RunsWithTheDefaultTimeout()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        var (results, _, timedOut) = await manager.ExecuteQueryAsync("SELECT 41 + 1 AS answer");

        timedOut.Should().BeFalse();
        results.Should().ContainSingle()
            .Which["answer"].Should().Be(42L);
    }

    [Test]
    public async Task ExecutePagedAsync_ObsoleteOverload_PagesWithTheDefaultTimeout()
    {
        using var manager = await ManagerWithPeople();

        var page = await manager.ExecutePagedAsync(
            "SELECT id FROM [result1]",
            new Paging { PageSize = 2, Sort = "id" },
            x => Validator.Validate(x, nameof(DatabaseEngineType.SQLite)),
            CancellationToken.None);

        page.TotalCount.Should().Be(3);
        page.Rows.Should().HaveCount(2);
    }
#pragma warning restore CS0618

    // Result-column names are caller-controlled — the aliases of step, source or LLM-written SQL — and each of these
    // closes one SQLite quoting style and appends a statement. The reviewer's reproduction appended
    // PRAGMA hard_heap_limit, which starved every later in-memory join in the process; user_version is the harmless
    // stand-in.
    [TestCase("a]);PRAGMA user_version=7;--")]
    [TestCase("a\");PRAGMA user_version=7;--")]
    [TestCase("a`);PRAGMA user_version=7;--")]
    [TestCase("a');PRAGMA user_version=7;--")]
    public async Task CreateTableFromResults_HostileColumnName_LoadsAsAPlainColumnAndNeverRunsAsSql(string columnName)
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        await manager.CreateTableFromResults(
            "result1",
            [new Dictionary<string, object?> { ["id"] = 1L, [columnName] = "loaded" }],
            Project());
        var (results, _, _) = await manager.ExecuteQueryAsync("SELECT * FROM [result1]", TimeoutSeconds, MaxRows, CancellationToken.None);

        results.Should().ContainSingle();
        results[0].Keys.Should().Equal(["id", columnName], "the column keeps its exact name");
        results[0][columnName].Should().Be("loaded");
        UserVersion(manager).Should().Be(0, "no part of a column name may run as SQL");
    }

    // Names of any length built only of quoting and statement characters load as one plain column each.
    [TestCase(";")]
    [TestCase(";;--")]
    [TestCase("]];PRAGMA user_version=7;--")]
    [TestCase("``);PRAGMA user_version=7;--")]
    public async Task CreateTableFromResults_SemicolonsAndRepeatedQuotes_StayOneColumn(string columnName)
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        await manager.CreateTableFromResults("result1", [new Dictionary<string, object?> { [columnName] = "kept" }], Project());
        var (results, _, _) = await manager.ExecuteQueryAsync("SELECT * FROM [result1]", TimeoutSeconds, MaxRows, CancellationToken.None);

        results.Should().ContainSingle().Which.Should().Equal(new Dictionary<string, object?> { [columnName] = "kept" });
        UserVersion(manager).Should().Be(0);
    }

    [Test]
    public async Task CreateTableFromResults_VeryLongNamesOfQuotesAndBrackets_StayPlainColumns()
    {
        var quotes = new string('"', 4000) + ");PRAGMA user_version=7;--";
        var brackets = new string(']', 4000) + ");PRAGMA user_version=7;--";
        var long1 = new string('x', 20_000);
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        await manager.CreateTableFromResults(
            "result1",
            [new Dictionary<string, object?> { [quotes] = 1L, [brackets] = 2L, [long1] = 3L }],
            Project());
        var (results, _, _) = await manager.ExecuteQueryAsync("SELECT * FROM [result1]", TimeoutSeconds, MaxRows, CancellationToken.None);

        results.Should().ContainSingle();
        results[0].Keys.Should().Equal([quotes, brackets, long1]);
        manager.AnalyzeDatabase().Tables.Keys.Should().Equal("result1");
        UserVersion(manager).Should().Be(0);
    }

    [Test]
    public async Task CreateTableFromResults_HostileColumnName_CannotCreateAnotherTable()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        await manager.CreateTableFromResults(
            "result1",
            [new Dictionary<string, object?> { ["a]);CREATE TABLE smuggled(x);--"] = 1L }],
            Project());

        manager.AnalyzeDatabase().Tables.Keys.Should().Equal("result1");
    }

    [Test]
    public async Task CreateTableFromResults_BracketsQuotesSpacesUnicodeAndControlCharacters_RoundTripByExactName()
    {
        var row = new Dictionary<string, object?>
        {
            ["weird] \"col\" name"] = "brackets and quotes",
            ["naïve 名前 ✓"] = "unicode",
            ["tab\tand\nnewline"] = "control characters",
            ["@p1"] = "parameter look-alike",
            ["{=p0}"] = "literal-token look-alike"
        };
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        await manager.CreateTableFromResults("result1", [row], Project());

        manager.AnalyzeDatabase().Tables["result1"].ColumnCount.Should().Be(5, "the analysis reads the schema while tables load");

        // Each value differs from its column name: a quoted name SQLite failed to resolve would come back as a string
        // literal, never as the loaded value.
        var (byName, _, _) = await manager.ExecuteQueryAsync(
            "SELECT \"weird] \"\"col\"\" name\" AS a, [naïve 名前 ✓] AS b, \"tab\tand\nnewline\" AS c, \"@p1\" AS d, \"{=p0}\" AS e FROM [result1]",
            TimeoutSeconds,
            MaxRows,
            CancellationToken.None);
        byName.Should().ContainSingle();
        byName[0].Values.Should().Equal("brackets and quotes", "unicode", "control characters", "parameter look-alike", "literal-token look-alike");

        var (all, _, _) = await manager.ExecuteQueryAsync("SELECT * FROM [result1]", TimeoutSeconds, MaxRows, CancellationToken.None);
        all.Should().ContainSingle()
            .Which.Should().Equal(row);
    }

    // A step's rows need not all carry the same keys (an API source's JSON objects, for one): the table has every key of
    // every row, in the order they first appear, and a row without one holds NULL there.
    [Test]
    public async Task CreateTableFromResults_AColumnOnlyLaterRowsCarry_IsLoaded()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        await manager.CreateTableFromResults(
            "result1",
            [
                new Dictionary<string, object?> { ["id"] = 1L },
                new Dictionary<string, object?> { ["id"] = 2L, ["note"] = "b" }
            ],
            Project());
        var (results, _, _) = await manager.ExecuteQueryAsync("SELECT * FROM [result1] ORDER BY id", TimeoutSeconds, MaxRows, CancellationToken.None);

        results.Should().HaveCount(2);
        results[0].Should().Equal(new Dictionary<string, object?> { ["id"] = 1L, ["note"] = null });
        results[1].Should().Equal(new Dictionary<string, object?> { ["id"] = 2L, ["note"] = "b" });
    }

    // SQLite compares column names ignoring ASCII case, so names that differ only so are one column, spelled as it first
    // appears: a row carrying it in another case still fills it, and a row carrying both spellings loads instead of
    // failing the table with a duplicate column.
    [Test]
    public async Task CreateTableFromResults_KeysDifferingOnlyInCase_LoadAsOneColumn()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        await manager.CreateTableFromResults(
            "result1",
            [
                new Dictionary<string, object?> { ["Id"] = 1L },
                new Dictionary<string, object?> { ["ID"] = 2L },
                new Dictionary<string, object?> { ["Id"] = 3L, ["id"] = 30L }
            ],
            Project());
        var (results, _, _) = await manager.ExecuteQueryAsync("SELECT * FROM [result1] ORDER BY 1", TimeoutSeconds, MaxRows, CancellationToken.None);

        results.Select(x => x.Keys.Single()).Should().AllBe("Id");
        results.Select(x => x["Id"]).Should().Equal(1L, 2L, 3L);
    }

    // A column's type comes from its first value that is not NULL, so a numeric column whose first row holds NULL (or
    // lacks it) still compares as a number.
    [Test]
    public async Task CreateTableFromResults_AColumnWhoseFirstValueIsNull_TakesTheTypeOfItsFirstValue()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        await manager.CreateTableFromResults(
            "result1",
            [
                new Dictionary<string, object?> { ["id"] = 1L, ["amount"] = null },
                new Dictionary<string, object?> { ["id"] = 2L },
                new Dictionary<string, object?> { ["id"] = 3L, ["amount"] = 5L, ["late"] = 7L }
            ],
            Project());
        var (results, _, _) = await manager.ExecuteQueryAsync("SELECT id, amount, late FROM [result1] WHERE amount = 5 AND late = 7", TimeoutSeconds, MaxRows, CancellationToken.None);

        results.Should().ContainSingle()
            .Which.Should().Equal(new Dictionary<string, object?> { ["id"] = 3L, ["amount"] = 5L, ["late"] = 7L });
    }

    // Only step references in the SQL itself become tables: the same text inside a string literal is a value and stays as
    // written, and a quote inside a comment or a quoted name opens no literal.
    [TestCase("SELECT * FROM @result1 WHERE note = 'see @result1'", "SELECT * FROM [result1] WHERE note = 'see @result1'")]
    [TestCase("SELECT 'it''s @result2' AS a FROM @result1", "SELECT 'it''s @result2' AS a FROM [result1]")]
    [TestCase("-- it's @result1\nSELECT * FROM @result1", "-- it's @result1\nSELECT * FROM [result1]")]
    [TestCase("SELECT \"don't\" FROM @RESULT1 /* it's */ JOIN @result2 ON 1 = 1", "SELECT \"don't\" FROM [result1] /* it's */ JOIN [result2] ON 1 = 1")]
    [TestCase("SELECT * FROM @result1 WHERE note = 'never closed @result2", "SELECT * FROM [result1] WHERE note = 'never closed @result2")]
    public void TranslateResultReferences_RewritesOnlyOutsideStringLiterals(string finalQuery, string expected)
    {
        InMemoryDatabaseManager.TranslateResultReferences(finalQuery).Should().Be(expected);
    }

    [Test]
    public async Task ExecuteQueryAsync_AStepReferenceInsideALiteral_IsComparedAsTheValue()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);
        await manager.CreateTableFromResults("result1", [new Dictionary<string, object?> { ["note"] = "see @result1" }], Project());

        var (results, _, _) = await manager.ExecuteQueryAsync(
            manager.TranslateFinalQuery("SELECT COUNT(*) AS n FROM @result1 WHERE note = 'see @result1'"),
            TimeoutSeconds,
            MaxRows,
            CancellationToken.None);

        results.Should().ContainSingle()
            .Which["n"].Should().Be(1L);
    }

    [TestCase("a\0b", "result1")]
    [TestCase("id", "res\0ult1")]
    public async Task CreateTableFromResults_NulInAName_IsRefusedBeforeAnythingLoads(string columnName, string tableName)
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        var act = () => manager.CreateTableFromResults(tableName, [new Dictionary<string, object?> { [columnName] = 1L }], Project());

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*NUL*");
        manager.AnalyzeDatabase().Tables.Should().BeEmpty();
    }

    // Statements a table load never needs, compiled on the store's connection while tables load (before any query).
    [TestCase("PRAGMA user_version = 7")]
    [TestCase("PRAGMA writable_schema = ON")]
    [TestCase("ATTACH DATABASE ':memory:' AS x")]
    [TestCase("DROP TABLE result1")]
    [TestCase("DELETE FROM result1")]
    [TestCase("UPDATE result1 SET id = 0")]
    [TestCase("ALTER TABLE result1 ADD COLUMN extra TEXT")]
    [TestCase("CREATE TEMP TABLE shadow (x)")]
    [TestCase("CREATE VIEW shadow AS SELECT 1")]
    [TestCase("CREATE INDEX shadow ON result1 (id)")]
    [TestCase("CREATE TRIGGER shadow AFTER INSERT ON result1 BEGIN SELECT 1; END")]
    [TestCase("SAVEPOINT shadow")]
    public async Task LoadPhase_NonLoadStatement_IsRefusedByTheLoadAuthorizer(string sql)
    {
        using var manager = await ManagerWithPeople();

        Prepare(manager, sql).Should().Be(raw.SQLITE_AUTH);
    }

    [TestCase("CREATE TABLE result2 (id INTEGER)")]
    [TestCase("INSERT INTO result1 (id) VALUES (4)")]
    [TestCase("SELECT COUNT(*) FROM result1")]
    [TestCase("BEGIN")]
    public async Task LoadPhase_LoadStatement_StillCompiles(string sql)
    {
        using var manager = await ManagerWithPeople();

        Prepare(manager, sql).Should().Be(raw.SQLITE_OK);
    }

    [Test]
    public async Task ExecuteQueryAsync_OversizedBlob_FailsAsTooBigAndTheStoreStaysUsable()
    {
        using var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);

        var act = () => manager.ExecuteQueryAsync("SELECT length(randomblob(100000000)) AS size", TimeoutSeconds, MaxRows, CancellationToken.None);

        await act.Should().ThrowAsync<SqliteException>()
            .Where(x => x.SqliteErrorCode == raw.SQLITE_TOOBIG);

        var (results, _, _) = await manager.ExecuteQueryAsync("SELECT length(randomblob(1000)) AS size", TimeoutSeconds, MaxRows, CancellationToken.None);

        results.Should().ContainSingle()
            .Which["size"].Should().Be(1000L);
    }

    private static async Task<InMemoryDatabaseManager> ManagerWithPeople()
    {
        var manager = new InMemoryDatabaseManager(NullLogger<InMemoryDatabaseManager>.Instance);
        await manager.CreateTableFromResults("result1", People(), Project());

        return manager;
    }

    private static List<IDictionary<string, object?>> People() =>
        Enumerable.Range(1, 3)
            .Select(x => (IDictionary<string, object?>)new Dictionary<string, object?> { ["id"] = (long)x })
            .ToList();

    private static ProjectInfo Project() =>
        new()
        {
            Name = "people",
            DatabaseEngine = nameof(DatabaseEngineType.PostgreSQL),
            DatabaseEngineType = DatabaseEngineType.PostgreSQL
        };

    /// <summary>Compiles and steps <paramref name="sql"/> on the store's connection; the first code that is not a success.</summary>
    private static int Run(InMemoryDatabaseManager manager, string sql)
    {
        var rc = raw.sqlite3_prepare_v2(manager.Handle, sql, out var statement);
        try
        {
            return rc != raw.SQLITE_OK ? rc : raw.sqlite3_step(statement);
        }
        finally
        {
            raw.sqlite3_finalize(statement);
        }
    }

    /// <summary>Compiles (never runs) <paramref name="sql"/> on the store's connection and returns SQLite's code.</summary>
    private static int Prepare(InMemoryDatabaseManager manager, string sql)
    {
        var rc = raw.sqlite3_prepare_v2(manager.Handle, sql, out var statement);
        raw.sqlite3_finalize(statement);

        return rc;
    }

    /// <summary>
    /// The database's user_version — what a smuggled <c>PRAGMA user_version=7</c> would have set. Lifts the store's
    /// authorizer to read it, so call it last.
    /// </summary>
    private static int UserVersion(InMemoryDatabaseManager manager)
    {
        raw.sqlite3_set_authorizer(manager.Handle, AllowEverything, null);
        raw.sqlite3_prepare_v2(manager.Handle, "PRAGMA user_version", out var statement).Should().Be(raw.SQLITE_OK);
        try
        {
            raw.sqlite3_step(statement).Should().Be(raw.SQLITE_ROW);

            return raw.sqlite3_column_int(statement, 0);
        }
        finally
        {
            raw.sqlite3_finalize(statement);
        }
    }

    private sealed record Paging : ListRequest;
}
