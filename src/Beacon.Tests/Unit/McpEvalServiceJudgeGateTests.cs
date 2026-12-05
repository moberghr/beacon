using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Beacon.AI.Services.Eval;
using Beacon.AI.Services.Knowledge;
using Beacon.AI.Services.LlmProviders;
using Beacon.AI.Services.Mcp;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.Models.Ai;
using Beacon.Core.Models.Providers;
using Beacon.Core.Services;
using Beacon.Core.Services.Providers;
using Beacon.Core.Services.Security;
using Beacon.Core.Services.Validation;
using Beacon.Tests.Common;
using Beacon.Core.Mcp;

namespace Beacon.Tests.Unit;

/// <summary>
/// SC7 — the LLM-as-judge is a PII-exposing path (it renders result-set rows into a prompt), so it MUST
/// stay off unless explicitly enabled. These tests drive the real <see cref="McpEvalService.RunAsync"/>
/// against a mocked <see cref="BeaconContext"/> (async-queryable doubles, no DB — §4.7) with a golden case
/// whose gold and generated result sets DIFFER (so the judge's <c>!passed</c> precondition holds). SQL
/// generation is mocked, so <see cref="ILlmProvider"/> is reachable ONLY through the judge — making its
/// call count a precise proof of the gate. With <c>EnableEvalJudge=false</c> the provider is never touched
/// (no row data leaves the process); with it true the judge runs exactly once.
/// </summary>
[TestFixture]
public class McpEvalServiceJudgeGateTests
{
    private const int RunId = 100;
    private const int CaseId = 7;
    private const int DataSourceId = 1;

    [Test]
    public async Task RunAsync_JudgeDisabled_NeverInvokesLlmProvider_EvenWhenResultsDiffer()
    {
        var llm = new Mock<ILlmProvider>();
        llm.Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse { Content = "EQUIVALENT" });

        var captured = new List<McpEvalResult>();
        var (service, run, _) = BuildService(llm, judgeEnabled: false, capturedResults: captured);

        await service.RunAsync(RunId, CancellationToken.None);

        // The gate: with the judge disabled the LLM provider is NEVER called, so no result-set rows are
        // ever rendered into a prompt and sent out of process (§1.6/§1.11).
        llm.Verify(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()), Times.Never);

        captured.Should().ContainSingle();
        captured[0].JudgeUsed.Should().BeFalse();
        captured[0].Passed.Should().BeFalse("the gold and generated result sets differ");
        run.Status.Should().Be("Completed");
    }

    [Test]
    public async Task RunAsync_JudgeEnabled_InvokesLlmProviderOnceForDifferingResults()
    {
        var llm = new Mock<ILlmProvider>();
        llm.Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse { Content = "EQUIVALENT" });

        var captured = new List<McpEvalResult>();
        var (service, _, _) = BuildService(llm, judgeEnabled: true, capturedResults: captured);

        await service.RunAsync(RunId, CancellationToken.None);

        llm.Verify(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()), Times.Once);

        captured.Should().ContainSingle();
        captured[0].JudgeUsed.Should().BeTrue();
        captured[0].JudgeVerdict.Should().Be("EQUIVALENT");
    }

    // The judge's prompt carries (redacted) result rows: the request is logged with the result-rows category, for the user
    // who started the run — never whom the job runs as, which is not looked up — or for the run job itself.
    [TestCase(12, "12")]
    [TestCase(null, "eval-run")]
    public async Task RunAsync_TheJudgesRequest_IsLoggedForWhoStartedTheRun(int? triggeredBy, string callerId)
    {
        var llm = new Mock<ILlmProvider>();
        llm.Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse { Content = "EQUIVALENT" });
        var log = new LogRecorder();
        var actors = new Mock<IBeaconActorAccessor>(MockBehavior.Strict);
        var (service, run, _) = BuildService(
            llm, judgeEnabled: true, capturedResults: [], egress: new LlmRowDataEgress(actors.Object, log.For<LlmRowDataEgress>()));
        run.TriggeredByUserId = triggeredBy;

        await service.RunAsync(RunId, CancellationToken.None);

        log.Entries.Should().ContainSingle()
            .Which.Message.Should().Be($"An LLM request carrying result-rows read from data sources {DataSourceId} of project 1 was handed to the provider for caller {callerId}");
        actors.Invocations.Should().BeEmpty();
    }

    [Test]
    public async Task RunAsync_RetainQueryContentFalse_DisablesJudgeAndRedactsPersistedResult_EvenWhenJudgeEnabledIsTrue()
    {
        // SC6: RetainQueryContent==false is a lock — it overrides EnableEvalJudge (JudgeAllowed) so the
        // judge NEVER renders result rows into a prompt (§1.6/§1.11), and the persisted result is
        // redacted (GeneratedSql/JudgeVerdict null) via McpContentRedactor.RedactEvalResult.
        var llm = new Mock<ILlmProvider>();
        llm.Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse { Content = "EQUIVALENT" });

        var captured = new List<McpEvalResult>();
        var (service, run, _) = BuildService(
            llm, judgeEnabled: true, capturedResults: captured, retainQueryContent: false);

        await service.RunAsync(RunId, CancellationToken.None);

        llm.Verify(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()), Times.Never);

        run.JudgeEnabled.Should().BeFalse("RetainQueryContent=false locks the judge off regardless of EnableEvalJudge");

        captured.Should().ContainSingle();
        captured[0].GeneratedSql.Should().BeNull();
        captured[0].JudgeVerdict.Should().BeNull();
    }

    [Test]
    public async Task RunAsync_MutatingGoldSql_IsNeverExecutedAgainstTheDataSource()
    {
        // A golden case whose GoldSql is a mutating statement (e.g. a bad promotion) MUST be blocked by the
        // eval service's own read-only gate (SqlReadOnlyAstValidator, applied inside ExecuteReadOnlyAsync)
        // BEFORE it can reach the provider — read-only is enforced here, not inherited (§1.5, lesson 2026-07-03).
        // The guardrail is mocked to pass, so the REAL AST validator is proven to be the blocking gate.
        var llm = new Mock<ILlmProvider>();
        llm.Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse { Content = "EQUIVALENT" });

        var captured = new List<McpEvalResult>();
        var (service, _, provider) = BuildService(
            llm, judgeEnabled: false, capturedResults: captured, goldSql: "DELETE FROM orders");

        await service.RunAsync(RunId, CancellationToken.None);

        // The mutating gold SQL is never handed to the provider for execution.
        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(
                It.IsAny<DataSource>(),
                It.Is<string>(s => s.Contains("DELETE")),
                It.IsAny<Dictionary<string, object?>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        captured.Should().ContainSingle();
        captured[0].Passed.Should().BeFalse();
        captured[0].FailureTag.Should().Be(McpEvalFailureTag.ExecutionError,
            "the gold SQL was rejected read-only before execution, so the case could not be scored as passing");
    }

    // TEST-1 (SC1, CRITICAL): a generation whose FIRST candidate fails execution once must still be
    // scored by the SAME repair-then-pass rule production `ask` gets — the eval harness runs the case
    // through the real AskSqlPipeline (via McpEvalService), not a bare GenerateAsync call, so its own
    // execution-repair loop gets exactly one chance to fix the SQL before the case is compared to gold.
    [Test]
    public async Task RunAsync_ExecutionRepairSucceeds_ScoresCasePassAndFailureTagNone()
    {
        const string badSql = "SELECT bad_col FROM orders";
        const string fixedSql = "SELECT 1 AS n";
        const string executionError = "column \"bad_col\" does not exist";

        var llm = new Mock<ILlmProvider>();

        var sqlGen = new Mock<ISqlGenerationService>();
        sqlGen
            .Setup(x => x.GenerateAsync(
                It.IsAny<ILlmProvider>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<McpSettingsData>(), It.IsAny<CancellationToken>(), It.IsAny<decimal?>()))
            .ReturnsAsync(new SqlGenerationResult(badSql, ["orders"]));
        sqlGen
            .Setup(x => x.RetryWithErrorAsync(
                It.IsAny<ILlmProvider>(), It.IsAny<string>(), badSql, It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<McpSettingsData>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(fixedSql);

        var captured = new List<McpEvalResult>();
        var (service, _, _) = BuildService(
            llm, judgeEnabled: false, capturedResults: captured,
            sqlGenOverride: sqlGen, failingExecution: (badSql, executionError));

        await service.RunAsync(RunId, CancellationToken.None);

        // Generation never reached the judge or any other LLM call — the repair itself is served by
        // the mocked ISqlGenerationService, so the ONLY thing left to assert is the persisted outcome.
        captured.Should().ContainSingle();
        captured[0].Passed.Should().BeTrue("the execution-repair loop fixed the SQL before comparing to gold");
        captured[0].FailureTag.Should().Be(McpEvalFailureTag.None);
        captured[0].GeneratedSql.Should().Be(fixedSql);
    }

    // The schema context is built once per case, by the pipeline; the eval reads the relevant tables from the pipeline's
    // outcome instead of building the same context a second time.
    [Test]
    public async Task RunAsync_BuildsTheSchemaContextOncePerCase()
    {
        var llm = new Mock<ILlmProvider>();
        var knowledge = new Mock<IKnowledgeGraphService>();

        var captured = new List<McpEvalResult>();
        var (service, _, _) = BuildService(llm, judgeEnabled: false, capturedResults: captured, knowledgeOverride: knowledge);

        await service.RunAsync(RunId, CancellationToken.None);

        captured.Should().ContainSingle();
        knowledge.Verify(
            x => x.GetSmartContextForAskAsync(DataSourceId, It.IsAny<int>(), It.IsAny<string>(), true, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task RunAsync_ARunWithoutAProject_IsRefused_BeforeAnyCaseRuns()
    {
        // Golden cases are project-scoped: a run without a project would evaluate every project's cases together.
        var llm = new Mock<ILlmProvider>();
        var captured = new List<McpEvalResult>();
        var (service, run, provider) = BuildService(llm, judgeEnabled: true, capturedResults: captured);
        run.ProjectId = null;

        var act = () => service.RunAsync(RunId, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        run.Status.Should().Be("Failed");
        run.Notes.Should().Be(McpEvalService.NoProjectNote);
        captured.Should().BeEmpty();
        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        llm.VerifyNoOtherCalls();
    }

    [Test]
    public async Task StartRunAsync_WithoutAProject_IsRefusedBeforeARunIsCreated()
    {
        var llm = new Mock<ILlmProvider>();
        var (service, _, _) = BuildService(llm, judgeEnabled: false, capturedResults: []);

        var act = () => service.StartRunAsync(null, 3, McpEvalRunTrigger.Manual, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(McpEvalService.NoProjectNote);
        llm.VerifyNoOtherCalls();
    }

    private static (McpEvalService Service, McpEvalRun Run, Mock<IDataSourceProvider> Provider) BuildService(
        Mock<ILlmProvider> llm, bool judgeEnabled, List<McpEvalResult> capturedResults, string goldSql = "SELECT 1 AS n",
        Mock<ISqlGenerationService>? sqlGenOverride = null, (string Sql, string Error)? failingExecution = null,
        bool retainQueryContent = true, ILlmRowDataEgress? egress = null, Mock<IKnowledgeGraphService>? knowledgeOverride = null)
    {
        var run = new McpEvalRun { Id = RunId, ProjectId = 1, Status = "Running" };
        var evalCase = new McpEvalCase
        {
            Id = CaseId,
            ProjectId = 1,
            DataSourceId = DataSourceId,
            Question = "how many orders were placed?",
            GoldSql = goldSql,
            IsActive = true
        };
        var dataSource = new DataSource
        {
            Id = DataSourceId,
            Name = "ds",
            DataSourceType = DataSourceType.Database,
            EncryptedConnectionData = "encrypted",
            DatabaseEngineType = DatabaseEngineType.PostgreSQL
        };

        // The case's data source is linked to the run's project: the eval runs a case only through that live link.
        var link = new ProjectDataSource { ProjectId = 1, DataSourceId = DataSourceId };

        var context = new EvalTestContext(
            BuildDbSet(new[] { run }).Object,
            BuildDbSet(new[] { evalCase }).Object,
            BuildDbSet(new[] { dataSource }).Object,
            BuildDbSet(new[] { link }).Object,
            BuildResultsDbSet(capturedResults).Object);

        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(context);

        var knowledge = knowledgeOverride ?? new Mock<IKnowledgeGraphService>();
        knowledge
            .Setup(x => x.GetSmartContextForAskAsync(DataSourceId, It.IsAny<int>(), It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SmartSchemaContext { FullContext = "schema", DatabaseDialect = "PostgreSql" });
        // Only reached by the pipeline's execution-repair path (TEST-1); harmless default otherwise.
        knowledge
            .Setup(x => x.GetTablesContextAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("");

        // Generation is mocked so the ONLY path that can reach ILlmProvider is the judge — unless the
        // caller supplies its own (TEST-1: a mock that also drives RetryWithErrorAsync).
        var sqlGen = sqlGenOverride ?? new Mock<ISqlGenerationService>();
        if (sqlGenOverride == null)
        {
            sqlGen
                .Setup(x => x.GenerateAsync(
                    It.IsAny<ILlmProvider>(), It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<McpSettingsData>(), It.IsAny<CancellationToken>(), It.IsAny<decimal?>()))
                .ReturnsAsync(new SqlGenerationResult("SELECT 2 AS n", ["orders"]));
        }

        // Provider returns DIFFERENT rows for gold ("SELECT 1") vs generated ("SELECT 2") — both succeed,
        // so fingerprints differ, the case does not pass, and the judge's precondition is satisfied.
        var provider = new Mock<IDataSourceProvider>();
        if (failingExecution is { } fail)
        {
            // The gate appends the row cap to the SQL the executor runs, so match on the statement prefix.
            provider
                .Setup(x => x.ExecuteReadOnlyQueryAsync(
                    It.IsAny<DataSource>(), It.Is<string>(s => s.StartsWith(fail.Sql)), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProviderQueryResult { Success = false, ErrorMessage = fail.Error });
        }

        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(
                It.IsAny<DataSource>(), It.Is<string>(s => s.Contains("SELECT 1")),
                It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult
            {
                Success = true,
                Rows = [new Dictionary<string, object?> { ["n"] = 1 }]
            });
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(
                It.IsAny<DataSource>(), It.Is<string>(s => s.Contains("SELECT 2")),
                It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult
            {
                Success = true,
                Rows = [new Dictionary<string, object?> { ["n"] = 2 }]
            });

        var providerFactory = new Mock<IDataSourceProviderFactory>();
        providerFactory
            .Setup(x => x.GetProvider(DataSourceType.Database))
            .Returns(provider.Object);

        var guardrail = new Mock<IQueryGuardrailService>();
        guardrail
            .Setup(x => x.ValidateQuery(It.IsAny<string>(), It.IsAny<QueryGuardrailOptions>()))
            .Returns(new Beacon.Core.Services.Security.QueryValidationResult(true));
        guardrail
            .Setup(x => x.IsPiiColumn(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>?>()))
            .Returns(false);

        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpSettingsData
            {
                EnableEvalJudge = judgeEnabled,
                EnablePiiDetection = false,
                MaxRowLimit = 1000,
                RetainQueryContent = retainQueryContent
            });

        var pipeline = new AskSqlPipeline(
            knowledge.Object,
            sqlGen.Object,
            TestSqlGate.Create(guardrail.Object),
            TestRowSecurity.Resolver,
            TestRowDataEgress.Discarding(),
            Options.Create(new McpDeploymentOptions()),
            new McpStatementLog(),
            NullLogger<AskSqlPipeline>.Instance);

        var service = new McpEvalService(
            factory.Object,
            pipeline,
            providerFactory.Object,
            guardrail.Object,
            TestSqlGate.Create(guardrail.Object),
            TestConfiguredDatabases.None,
            TestRowSecurity.Resolver,
            settings.Object,
            llm.Object,
            egress ?? TestRowDataEgress.Discarding(),
            NullLogger<McpEvalService>.Instance);

        return (service, run, provider);
    }

    private static Mock<DbSet<T>> BuildDbSet<T>(IEnumerable<T> data) where T : class
    {
        var queryable = data.AsQueryable();
        var set = new Mock<DbSet<T>>();
        set.As<IAsyncEnumerable<T>>()
            .Setup(x => x.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
            .Returns(() => new TestAsyncEnumerator<T>(data.GetEnumerator()));
        set.As<IQueryable<T>>().Setup(x => x.Provider).Returns(new TestAsyncQueryProvider<T>(queryable.Provider));
        set.As<IQueryable<T>>().Setup(x => x.Expression).Returns(queryable.Expression);
        set.As<IQueryable<T>>().Setup(x => x.ElementType).Returns(queryable.ElementType);
        set.As<IQueryable<T>>().Setup(x => x.GetEnumerator()).Returns(() => data.GetEnumerator());
        return set;
    }

    // Captures every Add so the persisted per-case result can be asserted without a real SaveChanges.
    private static Mock<DbSet<McpEvalResult>> BuildResultsDbSet(List<McpEvalResult> captured)
    {
        var set = BuildDbSet(captured);
        set.Setup(x => x.Add(It.IsAny<McpEvalResult>()))
            .Callback<McpEvalResult>(captured.Add);
        return set;
    }

    /// <summary>
    /// A <see cref="BeaconContext"/> whose eval, data-source and project-link sets resolve to the supplied mocked sets.
    /// <c>RunAsync</c> never touches <c>Database</c>, so no provider spoofing is needed. SaveChanges is a no-op.
    /// </summary>
    private sealed class EvalTestContext : BeaconContext
    {
        private static readonly DbContextOptions<EvalTestContext> Options =
            new DbContextOptionsBuilder<EvalTestContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .Options;

        private readonly DbSet<McpEvalRun> _runs;
        private readonly DbSet<McpEvalCase> _cases;
        private readonly DbSet<DataSource> _dataSources;
        private readonly DbSet<ProjectDataSource> _links;
        private readonly DbSet<McpEvalResult> _results;

        public EvalTestContext(
            DbSet<McpEvalRun> runs,
            DbSet<McpEvalCase> cases,
            DbSet<DataSource> dataSources,
            DbSet<ProjectDataSource> links,
            DbSet<McpEvalResult> results)
            : base(Options, "beacon")
        {
            _runs = runs;
            _cases = cases;
            _dataSources = dataSources;
            _links = links;
            _results = results;
        }

        public override DbSet<TEntity> Set<TEntity>() where TEntity : class
        {
            if (typeof(TEntity) == typeof(McpEvalRun))
            {
                return (DbSet<TEntity>)(object)_runs;
            }

            if (typeof(TEntity) == typeof(McpEvalCase))
            {
                return (DbSet<TEntity>)(object)_cases;
            }

            if (typeof(TEntity) == typeof(DataSource))
            {
                return (DbSet<TEntity>)(object)_dataSources;
            }

            if (typeof(TEntity) == typeof(ProjectDataSource))
            {
                return (DbSet<TEntity>)(object)_links;
            }

            if (typeof(TEntity) == typeof(McpEvalResult))
            {
                return (DbSet<TEntity>)(object)_results;
            }

            return base.Set<TEntity>();
        }

        public override int SaveChanges() => 0;

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}
