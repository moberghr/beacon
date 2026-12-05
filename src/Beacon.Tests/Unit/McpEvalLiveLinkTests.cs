using Beacon.AI.Services.Eval;
using Beacon.AI.Services.Knowledge;
using Beacon.AI.Services.LlmProviders;
using Beacon.AI.Services.Mcp;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Mcp;
using Beacon.Core.Models;
using Beacon.Core.Models.Ai;
using Beacon.Core.Models.Providers;
using Beacon.Core.Services;
using Beacon.Core.Services.Providers;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// A golden case runs only through its project's live link to a data source Beacon reads (§1.12, §1.13): the eval run (once
/// up front and again right before each case), the replay gate's single-case probe
/// (<see cref="McpEvalService.EvaluateCasePassesAsync"/>) and the gold SQL replay check the link in SQL right before any
/// statement or LLM call. A case whose source was unlinked from the project, linked only to
/// another project, disabled or made a migration write target since it was stored is not run: the run records it as not
/// evaluated (<see cref="McpEvalFailureTag.HarnessError"/>, a generic note), the probe answers "not measurable", the replay
/// "did not run" — and the provider, the SQL generation and the LLM are never reached for it. A run none of whose cases
/// could be evaluated fails instead of reading as 0% execution accuracy. The real
/// <see cref="McpEvalService"/> over in-memory sets (no database, §4.7), and over captured SQL to show the check is SQL.
/// </summary>
[TestFixture]
public class McpEvalLiveLinkTests
{
    private const int RunId = 100;
    private const int ProjectId = 1;
    private const int OtherProjectId = 2;
    private const int LinkedSourceId = 10;
    private const int CheckedSourceId = 20;
    private const int LinkedCaseId = 7;
    private const int CheckedCaseId = 8;
    private const string Question = "how many orders were placed?";
    private const string GoldSql = "SELECT 1 AS n";

    [TestCase("unlinked")]
    [TestCase("linked to another project")]
    [TestCase("disabled")]
    [TestCase("a migration write target")]
    public async Task RunAsync_ACaseOnASourceTheProjectDoesNotReadNow_IsNotRun_AndRecordedAsNotEvaluated(string state)
    {
        var harness = new Harness(state);

        await harness.Service.RunAsync(RunId, CancellationToken.None);

        harness.Provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(
                It.Is<DataSource>(y => y.Id == CheckedSourceId), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        harness.Knowledge.Verify(
            x => x.GetSmartContextForAskAsync(CheckedSourceId, It.IsAny<int>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never);
        harness.SqlGeneration.Verify(
            x => x.GenerateAsync(
                It.IsAny<ILlmProvider>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<McpSettingsData>(), It.IsAny<CancellationToken>(), It.IsAny<decimal?>()),
            Times.Once,
            "only the case on the linked source generates SQL");
        harness.Llm.VerifyNoOtherCalls();

        var notRun = harness.Results.Should().ContainSingle(x => x.EvalCaseId == CheckedCaseId).Subject;
        notRun.Passed.Should().BeFalse();
        notRun.FailureTag.Should().Be(McpEvalFailureTag.HarnessError, "a case that cannot run is excluded from execution accuracy");
        notRun.ExecutionError.Should().Be(McpEvalService.UnlinkedDataSourceNote);
        notRun.GeneratedSql.Should().BeNull();
        notRun.ResultRowCount.Should().BeNull();

        harness.Run.Status.Should().Be("Completed");
        harness.Run.TotalCases.Should().Be(2);
        harness.Run.PassedCases.Should().Be(1);
        harness.Run.ExecutionAccuracy.Should().Be(1.0, "the case that did not run is left out of the denominator");
        harness.Run.Notes.Should().Be(
            "1 of 2 case(s) could not be evaluated (not run: data source not linked to the project or not readable) and are excluded from execution accuracy.");
    }

    [Test]
    public async Task RunAsync_ACaseOnASourceTheProjectLinks_StillRuns_GoldAndGenerated()
    {
        var harness = new Harness("linked");

        await harness.Service.RunAsync(RunId, CancellationToken.None);

        harness.Results.Should().HaveCount(2);
        harness.Results.Should().OnlyContain(x => x.Passed && x.FailureTag == McpEvalFailureTag.None);
        harness.Provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(
                It.Is<DataSource>(y => y.Id == CheckedSourceId), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2),
            "the gold SQL and the generated SQL both run on a linked, readable source");
        harness.Run.PassedCases.Should().Be(2);
        harness.Run.Notes.Should().BeNull();
        harness.Logs.Entries.Should().NotContain(x => x.Level == LogLevel.Warning);
    }

    // The run's log names the run, the project and counts only: never the question, the SQL or a data source's name.
    [Test]
    public async Task RunAsync_LogsTheCasesNotRun_ByIdsAndCountsOnly()
    {
        var harness = new Harness("unlinked");

        await harness.Service.RunAsync(RunId, CancellationToken.None);

        var warning = harness.Logs.Entries.Should().ContainSingle(x => x.Level == LogLevel.Warning).Subject;
        warning.Message.Should().Be(
            $"Eval run {RunId} (project {ProjectId}): 1 of 2 case(s) are not run, their data source is not linked to the project or not readable");
        harness.Logs.Contains(Question).Should().BeFalse();
        harness.Logs.Contains(GoldSql).Should().BeFalse();
        harness.Logs.Contains("sales").Should().BeFalse();
    }

    // The link is checked again right before each case's SQL (§1.13): a source unlinked while the run is in progress stops
    // at the next case, which reaches neither the data source, the SQL generation nor the LLM.
    [Test]
    public async Task RunAsync_ASourceUnlinkedWhileTheRunIsInProgress_StopsAtTheNextCase()
    {
        var harness = new Harness("linked");
        harness.Provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Callback(() => harness.Links.RemoveAll(x => x.DataSourceId == CheckedSourceId))
            .ReturnsAsync(new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["n"] = 1 }] });

        await harness.Service.RunAsync(RunId, CancellationToken.None);

        harness.Provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(
                It.Is<DataSource>(y => y.Id == CheckedSourceId), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        harness.Knowledge.Verify(
            x => x.GetSmartContextForAskAsync(CheckedSourceId, It.IsAny<int>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never);
        harness.SqlGeneration.Verify(
            x => x.GenerateAsync(
                It.IsAny<ILlmProvider>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<McpSettingsData>(), It.IsAny<CancellationToken>(), It.IsAny<decimal?>()),
            Times.Once,
            "only the first case, run while its source was still linked, generates SQL");
        harness.Llm.VerifyNoOtherCalls();
        harness.Results.Should().ContainSingle(x => x.EvalCaseId == LinkedCaseId).Which.Passed.Should().BeTrue();
        var stopped = harness.Results.Should().ContainSingle(x => x.EvalCaseId == CheckedCaseId).Subject;
        stopped.FailureTag.Should().Be(McpEvalFailureTag.HarnessError);
        stopped.ExecutionError.Should().Be(McpEvalService.UnlinkedDataSourceNote);
        harness.Run.Status.Should().Be("Completed");
        harness.Run.PassedCases.Should().Be(1);
    }

    // A run none of whose cases could be evaluated never reads as 0% execution accuracy: it fails, its totals unset as on
    // any other failed run, and its note says why by counts only.
    [Test]
    public async Task RunAsync_WhereNoCaseCouldRun_Fails_AndSaysWhy()
    {
        var harness = new Harness("unlinked", firstLinked: false);

        await harness.Service.RunAsync(RunId, CancellationToken.None);

        harness.Run.Status.Should().Be("Failed");
        harness.Run.TotalCases.Should().Be(0);
        harness.Run.PassedCases.Should().Be(0);
        harness.Run.ExecutionAccuracy.Should().Be(0.0);
        harness.Run.Notes.Should().Be(
            "None of the 2 case(s) could be evaluated (not run: data source not linked to the project or not readable): the run has no execution accuracy.");
        harness.Results.Should().HaveCount(2)
            .And.OnlyContain(x => x.FailureTag == McpEvalFailureTag.HarnessError && x.ExecutionError == McpEvalService.UnlinkedDataSourceNote);
        harness.Provider.Invocations.Should().BeEmpty();
        harness.SqlGeneration.Invocations.Should().BeEmpty();
        harness.Logs.Contains(Question).Should().BeFalse();
    }

    // When the cases left out are of both kinds, the note counts each: the ones not run for their data source and the
    // harness errors.
    [Test]
    public async Task RunAsync_WhereNoCaseCouldBeEvaluated_ForBothReasons_Fails_AndCountsEach()
    {
        var harness = new Harness("unlinked");
        harness.Knowledge
            .Setup(x => x.GetSmartContextForAskAsync(LinkedSourceId, It.IsAny<int>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the knowledge store is unavailable"));

        await harness.Service.RunAsync(RunId, CancellationToken.None);

        harness.Run.Status.Should().Be("Failed");
        harness.Run.TotalCases.Should().Be(0);
        harness.Run.Notes.Should().Be(
            "None of the 2 case(s) could be evaluated (1 not run: data source not linked to the project or not readable, 1 harness/infrastructure error(s)): the run has no execution accuracy.");
        harness.Provider.Invocations.Should().BeEmpty();
    }

    // The run's data-source read carries the project's readable links as a subquery, in SQL. The save after it is not
    // scripted (only the reads matter here), so the run ends with the save failing on the capture's refusal.
    [TestCase(false)]
    [TestCase(true)]
    public async Task RunAsync_ReadsOnlyTheProjectsReadableSources_InSql(bool onSqlServer)
    {
        var capture = (onSqlServer ? SqlCapture.OnSqlServer() : new SqlCapture())
            .ThenRow(RunId, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), 0.0, false, DBNull.Value, 0, ProjectId, "Running", 0, 0, DBNull.Value)
            .ThenRow(CheckedCaseId, ProjectId, CheckedSourceId, Question, GoldSql, DBNull.Value)
            .ThenNoRows();
        var harness = new Harness("linked", capture.Factory());

        var act = () => harness.Service.RunAsync(RunId, CancellationToken.None);

        await act.Should().ThrowAsync<DbUpdateException>().WithInnerException(typeof(SqlCapturedException));
        harness.Provider.Invocations.Should().BeEmpty();
        harness.SqlGeneration.Invocations.Should().BeEmpty();
        capture.Commands.Should().HaveCountGreaterThan(2);
        var sql = capture.Commands[2];
        if (onSqlServer)
        {
            sql.Should().Contain("FROM [beacon].[DataSources] AS [d]")
                .And.Contain("FROM [beacon].[ProjectDataSources] AS [p]")
                .And.Contain("[AllowMigrationWrites]")
                .And.Contain("[DisabledTime] IS NULL")
                .And.Contain("[p].[ProjectId] = @projectId");
            return;
        }

        sql.Should().Contain("FROM beacon.data_sources AS d")
            .And.Contain("FROM beacon.project_data_sources AS p")
            .And.Contain("allow_migration_writes")
            .And.Contain("disabled_time IS NULL")
            .And.Contain("p.project_id = @projectId");
    }

    [TestCase("unlinked")]
    [TestCase("linked to another project")]
    [TestCase("disabled")]
    [TestCase("a migration write target")]
    public async Task EvaluateCasePassesAsync_OnASourceTheProjectDoesNotReadNow_IsNotMeasurable_AndRunsNothing(string state)
    {
        var harness = new Harness(state);

        var evaluation = await harness.Service.EvaluateCasePassesAsync(
            CheckedSourceId, ProjectId, Question, GoldSql, goldResultFingerprint: "frozen", extraContext: null, CancellationToken.None);

        evaluation.Should().Be(new CaseEvaluation(false, false));
        harness.Provider.Invocations.Should().BeEmpty();
        harness.Knowledge.Invocations.Should().BeEmpty();
        harness.SqlGeneration.Invocations.Should().BeEmpty();
        harness.Llm.VerifyNoOtherCalls();
        harness.Logs.Contains(Question).Should().BeFalse();
        harness.Logs.Contains(GoldSql).Should().BeFalse();
    }

    [Test]
    public async Task EvaluateCasePassesAsync_OnASourceTheProjectLinks_RunsAndIsMeasurable()
    {
        var harness = new Harness("linked");

        var evaluation = await harness.Service.EvaluateCasePassesAsync(
            CheckedSourceId, ProjectId, Question, GoldSql, goldResultFingerprint: null, extraContext: null, CancellationToken.None);

        evaluation.Should().Be(new CaseEvaluation(true, true));
        harness.Provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(
                It.Is<DataSource>(y => y.Id == CheckedSourceId), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    // The probe's link check is one read: the data source joined to the project's readable links, in SQL.
    [TestCase(false)]
    [TestCase(true)]
    public async Task EvaluateCasePassesAsync_ChecksTheLiveLink_InSql(bool onSqlServer)
    {
        var capture = (onSqlServer ? SqlCapture.OnSqlServer() : new SqlCapture()).ThenNoRows();
        var harness = new Harness("linked", capture.Factory());

        var evaluation = await harness.Service.EvaluateCasePassesAsync(
            CheckedSourceId, ProjectId, Question, GoldSql, goldResultFingerprint: null, extraContext: null, CancellationToken.None);

        evaluation.Measurable.Should().BeFalse();
        harness.Provider.Invocations.Should().BeEmpty();
        var sql = capture.Commands.Should().ContainSingle().Subject;
        if (onSqlServer)
        {
            sql.Should().Contain("FROM [beacon].[DataSources] AS [d]")
                .And.Contain("FROM [beacon].[ProjectDataSources] AS [p]")
                .And.Contain("[AllowMigrationWrites]")
                .And.Contain("[DisabledTime] IS NULL")
                .And.Contain("[p].[ProjectId] = @projectId");
            return;
        }

        sql.Should().Contain("FROM beacon.data_sources AS d")
            .And.Contain("FROM beacon.project_data_sources AS p")
            .And.Contain("allow_migration_writes")
            .And.Contain("disabled_time IS NULL")
            .And.Contain("p.project_id = @projectId");
    }

    // The gold SQL replay's link check is one EXISTS read over the project's readable links.
    [TestCase(false)]
    [TestCase(true)]
    public async Task ReplayGoldSqlAsync_ChecksTheLiveLink_InSql(bool onSqlServer)
    {
        var capture = (onSqlServer ? SqlCapture.OnSqlServer() : new SqlCapture()).ThenScalar(false);
        var harness = new Harness("linked", capture.Factory());

        var replay = await harness.Service.ReplayGoldSqlAsync(CheckedSourceId, ProjectId, GoldSql, CancellationToken.None);

        replay.Should().Be(GoldSqlReplay.DidNotRun);
        harness.Provider.Invocations.Should().BeEmpty();
        var sql = capture.Commands.Should().ContainSingle().Subject;
        sql.Should().Contain("EXISTS");
        if (onSqlServer)
        {
            sql.Should().Contain("FROM [beacon].[ProjectDataSources] AS [p]")
                .And.Contain("[AllowMigrationWrites]")
                .And.Contain("[DisabledTime] IS NULL");
            return;
        }

        sql.Should().Contain("FROM beacon.project_data_sources AS p")
            .And.Contain("allow_migration_writes")
            .And.Contain("disabled_time IS NULL");
    }

    /// <summary>
    /// The real eval service over project <see cref="ProjectId"/>'s run with two active cases: <see cref="LinkedCaseId"/> on
    /// <see cref="LinkedSourceId"/>, linked and readable, and <see cref="CheckedCaseId"/> on <see cref="CheckedSourceId"/>,
    /// whose state is "linked", "unlinked", "linked to another project", "disabled" or "a migration write target" (with
    /// <c>firstLinked</c> false the first source is unlinked too). The generated SQL equals the gold SQL and the provider
    /// answers every statement with the same row, so every case that runs passes; the judge is off, so the strict LLM is
    /// never called. With <c>capture</c>, contexts come from that SQL capture instead of the in-memory sets.
    /// </summary>
    private sealed class Harness
    {
        private readonly List<object> _saved = [];

        public Harness(string state, IDbContextFactory<BeaconContext>? capture = null, bool firstLinked = true)
        {
            Run = new McpEvalRun { Id = RunId, ProjectId = ProjectId, Status = "Running" };
            var linkedSource = Source(LinkedSourceId);
            var checkedSource = Source(CheckedSourceId);
            checkedSource.DisabledTime = state == "disabled" ? DateTime.UtcNow : null;
            checkedSource.AllowMigrationWrites = state == "a migration write target";

            if (firstLinked)
            {
                Links.Add(new ProjectDataSource { ProjectId = ProjectId, DataSourceId = LinkedSourceId, DataSource = linkedSource });
            }

            if (state != "unlinked")
            {
                var linkedProject = state == "linked to another project" ? OtherProjectId : ProjectId;
                Links.Add(new ProjectDataSource { ProjectId = linkedProject, DataSourceId = CheckedSourceId, DataSource = checkedSource });
            }

            var runs = new List<McpEvalRun> { Run };
            var cases = new List<McpEvalCase> { Case(LinkedCaseId, LinkedSourceId), Case(CheckedCaseId, CheckedSourceId) };
            var sources = new List<DataSource> { linkedSource, checkedSource };
            var factory = new Mock<IDbContextFactory<BeaconContext>>();
            factory
                .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new RecordingBeaconContext(
                    new Dictionary<Type, object>
                    {
                        [typeof(McpEvalRun)] = RecordingBeaconContext.MemorySet(runs, _saved),
                        [typeof(McpEvalCase)] = RecordingBeaconContext.MemorySet(cases, _saved),
                        [typeof(DataSource)] = RecordingBeaconContext.MemorySet(sources, _saved),
                        [typeof(ProjectDataSource)] = RecordingBeaconContext.MemorySet(Links, _saved),
                        [typeof(McpEvalResult)] = RecordingBeaconContext.MemorySet(new List<McpEvalResult>(), _saved)
                    },
                    _saved));

            Knowledge
                .Setup(x => x.GetSmartContextForAskAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SmartSchemaContext { FullContext = "schema", DatabaseDialect = "PostgreSql" });
            Knowledge
                .Setup(x => x.GetTablesContextAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync("");
            SqlGeneration
                .Setup(x => x.GenerateAsync(
                    It.IsAny<ILlmProvider>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<McpSettingsData>(), It.IsAny<CancellationToken>(), It.IsAny<decimal?>()))
                .ReturnsAsync(new SqlGenerationResult(GoldSql, ["orders"]));
            Provider
                .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["n"] = 1 }] });

            var providerFactory = new Mock<IDataSourceProviderFactory>();
            providerFactory
                .Setup(x => x.GetProvider(DataSourceType.Database))
                .Returns(Provider.Object);

            var settings = SettingsProviderMock.Create(new McpSettingsData { MaxRowLimit = 1000, EnableEvalJudge = false });
            var gate = TestSqlGate.Create();
            var pipeline = new AskSqlPipeline(
                Knowledge.Object,
                SqlGeneration.Object,
                gate,
                TestRowSecurity.Resolver,
                TestRowDataEgress.Discarding(),
                Options.Create(new McpDeploymentOptions()),
                new McpStatementLog(),
                NullLogger<AskSqlPipeline>.Instance);

            Service = new McpEvalService(
                capture ?? factory.Object,
                pipeline,
                providerFactory.Object,
                new QueryGuardrailService(),
                gate,
                TestConfiguredDatabases.None,
                TestRowSecurity.Resolver,
                settings.Object,
                Llm.Object,
                TestRowDataEgress.Discarding(),
                Logs.For<McpEvalService>());
        }

        public McpEvalService Service { get; }

        public McpEvalRun Run { get; }

        /// <summary>The project links every context reads, live: a test may change them while the run is in progress.</summary>
        public List<ProjectDataSource> Links { get; } = [];

        /// <summary>The results the run added, one per case.</summary>
        public IReadOnlyList<McpEvalResult> Results => _saved.OfType<McpEvalResult>().ToList();

        public Mock<IDataSourceProvider> Provider { get; } = new();

        public Mock<IKnowledgeGraphService> Knowledge { get; } = new();

        public Mock<ISqlGenerationService> SqlGeneration { get; } = new();

        public Mock<ILlmProvider> Llm { get; } = new(MockBehavior.Strict);

        public LogRecorder Logs { get; } = new();

        private static DataSource Source(int id)
        {
            return new DataSource
            {
                Id = id,
                Name = "sales",
                DataSourceType = DataSourceType.Database,
                DatabaseEngineType = DatabaseEngineType.PostgreSQL,
                EncryptedConnectionData = "encrypted"
            };
        }

        private static McpEvalCase Case(int id, int dataSourceId)
        {
            return new McpEvalCase
            {
                Id = id,
                ProjectId = ProjectId,
                DataSourceId = dataSourceId,
                Question = Question,
                GoldSql = GoldSql,
                IsActive = true
            };
        }
    }
}
