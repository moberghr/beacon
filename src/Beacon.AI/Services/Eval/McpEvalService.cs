using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.AI.Services.Knowledge;
using Beacon.AI.Services.LlmProviders;
using Beacon.AI.Services.Mcp;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.Models;
using Beacon.Core.Models.Providers;
using Beacon.Core.RowSecurity;
using Beacon.Core.Services;
using Beacon.Core.Services.Providers;
using Beacon.Core.Services.Retention;
using Beacon.Core.Services.Security;
using Beacon.Core.Services.Validation;

namespace Beacon.AI.Services.Eval;

/// <summary>
/// Executes the MCP text-to-SQL eval harness (§ Architecture ①). For each active golden case it runs the
/// generated side through the SAME <see cref="IAskSqlPipeline"/> instance type production `ask` uses
/// (SC1), via a per-case <see cref="EvalReadOnlySqlExecutor"/> that forces read-only regardless of the
/// per-project flag; the gold SQL executes through that SAME executor
/// (<see cref="SqlReadOnlyAstValidator"/> + <see cref="IQueryGuardrailService"/> applied before every
/// execution — read-only is NOT inherited from any wrapper; §1.5, lesson 2026-07-03). Execution-accuracy
/// is scored by comparing result-set fingerprints, and a failure tag distinguishes retrieval from
/// SQL-reasoning from execution failures. The LLM-as-judge is invoked ONLY when
/// <c>EnableEvalJudge</c> is true and, when invoked, sees only a PII-redacted representation (§1.6/§1.11).
/// Mirrors the <see cref="IMcpLearningAggregationService"/> split: interface in Core, impl here, wired
/// at the composition root; one context / one SaveChanges per unit of work (§5.7).
/// </summary>
internal sealed class McpEvalService(
    IDbContextFactory<BeaconContext> contextFactory,
    IAskSqlPipeline askSqlPipeline,
    IDataSourceProviderFactory providerFactory,
    IQueryGuardrailService guardrailService,
    ISqlExecutionGate sqlGate,
    IConfiguredDatabaseResolver configuredDatabases,
    IRowSecurityResolver rowSecurityResolver,
    IMcpSettingsProvider settingsProvider,
    ILlmProvider llmProvider,
    ILlmRowDataEgress rowDataEgress,
    ILogger<McpEvalService> logger,
    ISqlExecutionAudit? executionAudit = null) : IMcpEvalService
{
    // Hard cap on rows handed to the (opt-in, PII-redacted) judge so a large result set never balloons
    // the prompt — the judge only needs a structural sample to spot a cosmetic-only difference.
    private const int MaxJudgeRows = 20;

    internal const string NoProjectNote = "An eval run needs a project: runs without one are refused.";

    /// <summary>What a case records when its data source is not linked to the run's project now, or Beacon does not read it.</summary>
    internal const string UnlinkedDataSourceNote =
        "The case's data source is not linked to the project, or Beacon does not read it now: the case was not run.";

    // How a run's note names the cases left out for their data source.
    private const string NotRunReason = "not run: data source not linked to the project or not readable";

    /// <summary>Who the egress log names for the replay verification of a learned pattern (a background job).</summary>
    internal const string ReplayCallerId = "pattern-replay";

    // An eval run is a background job: the egress log names the user who started it, or the job itself, never whom the
    // job happens to run as.
    internal static string EvalCallerId(int? triggeredByUserId)
    {
        return triggeredByUserId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "eval-run";
    }

    public async Task<int> StartRunAsync(int? projectId, int? userId, McpEvalRunTrigger trigger, CancellationToken ct)
    {
        // Golden cases are project-scoped grounding (§1.12): a run without a project is refused before it is created.
        if (projectId == null)
        {
            throw new InvalidOperationException(NoProjectNote);
        }

        var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId.Value, ct);

        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var run = new McpEvalRun
        {
            ProjectId = projectId,
            TriggeredByUserId = userId,
            Status = "Running",
            JudgeEnabled = JudgeAllowed(settings),
            Trigger = trigger
        };

        context.McpEvalRuns.Add(run);
        await context.SaveChangesAsync(ct);

        return run.Id;
    }

    public async Task RunAsync(int runId, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var run = await context.McpEvalRuns
            .Where(x => x.Id == runId)
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException($"Eval run {runId} not found.");

        // Golden cases are project-scoped grounding (§1.12): a run without a project would evaluate every project's
        // cases in one run, so it is refused before any case runs.
        if (run.ProjectId == null)
        {
            run.Status = "Failed";
            run.Notes = NoProjectNote;
            await context.SaveChangesAsync(ct);
            logger.LogWarning("Eval run {RunId} refused: it has no project", runId);

            throw new InvalidOperationException(NoProjectNote);
        }

        var projectId = run.ProjectId.Value;
        var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId, ct);

        run.JudgeEnabled = JudgeAllowed(settings);

        try
        {
            var cases = await context.McpEvalCases
                .Where(x => x.IsActive)
                .Where(x => x.ProjectId == projectId)
                .OrderBy(x => x.Id)
                .Select(x =>
                    new EvalCaseData
                    {
                        Id = x.Id,
                        ProjectId = x.ProjectId,
                        DataSourceId = x.DataSourceId,
                        Question = x.Question,
                        GoldSql = x.GoldSql,
                        GoldResultFingerprint = x.GoldResultFingerprint
                    })
                .ToListAsync(ct);

            var dataSourceIds = cases
                .Select(x => x.DataSourceId)
                .Distinct()
                .ToList();

            // Only the sources the project links now and Beacon reads (not disabled, not a migration write target), checked
            // on every run (§1.12, §1.13): a case stored while its source belonged to the project never runs on it after an
            // unlink. A case whose source is left out is recorded as not evaluated, before any SQL or LLM call.
            var linkedSourceIds = context.ProjectDataSources
                .WhereReadable()
                .Where(x => x.ProjectId == projectId)
                .Select(x => x.DataSourceId);
            var dataSources = await context.DataSources
                .Where(x => dataSourceIds.Contains(x.Id))
                .Where(x => linkedSourceIds.Contains(x.Id))
                .ToListAsync(ct);

            var dataSourcesById = dataSources.ToDictionary(x => x.Id);

            var unlinkedCases = cases.Count(x => !dataSourcesById.ContainsKey(x.DataSourceId));
            if (unlinkedCases > 0)
            {
                logger.LogWarning(
                    "Eval run {RunId} (project {ProjectId}): {UnlinkedCases} of {TotalCases} case(s) are not run, their data source is not linked to the project or not readable",
                    runId, projectId, unlinkedCases, cases.Count);
            }

            var passed = 0;
            var errored = 0;
            var notRun = 0;
            foreach (var evalCase in cases)
            {
                var result = await EvaluateCaseAsync(runId, EvalCallerId(run.TriggeredByUserId), evalCase, dataSourcesById, settings, ct);
                if (result.Passed)
                {
                    passed++;
                }
                else if (result.FailureTag == McpEvalFailureTag.HarnessError)
                {
                    errored++;
                    if (result.ExecutionError == UnlinkedDataSourceNote)
                    {
                        notRun++;
                    }
                }

                if (!settings.RetainQueryContent)
                {
                    McpContentRedactor.RedactEvalResult(result);
                }

                context.McpEvalResults.Add(result);
            }

            // Execution accuracy is scored ONLY over cases that were actually evaluated — cases not run for their data source
            // and harness/infra failures (LLM outage, DB blip) are excluded so a mid-run outage does not silently deflate the
            // headline metric. The excluded counts are surfaced on the run.
            var evaluated = cases.Count - errored;
            run.Notes = RunNote(cases.Count, notRun, errored - notRun);
            if (cases.Count > 0 && evaluated == 0)
            {
                // Nothing could be measured: the run fails, its totals left unset as on any other failed run, so it never
                // reads as 0% execution accuracy. Each case's result says why it was not evaluated.
                run.Status = "Failed";
                await context.SaveChangesAsync(ct);

                logger.LogWarning(
                    "Eval run {RunId} failed: none of its {TotalCases} case(s) could be evaluated ({NotRun} not run for their data source, {HarnessErrors} harness error(s))",
                    runId, cases.Count, notRun, errored - notRun);

                return;
            }

            run.TotalCases = cases.Count;
            run.PassedCases = passed;
            run.ExecutionAccuracy = evaluated > 0 ? (double)passed / evaluated : 0.0;
            run.Status = "Completed";

            await context.SaveChangesAsync(ct);

            logger.LogInformation(
                "Eval run {RunId} completed: {Passed}/{Evaluated} evaluated cases passed (EX {Accuracy:P1}); {Errored} not evaluated ({NotRun} not run for their data source)",
                runId, passed, evaluated, run.ExecutionAccuracy, errored, notRun);
        }
        catch (OperationCanceledException)
        {
            // A job timeout or shutdown cancels the run: close its row so it never stays Running.
            run.Status = "Failed";
            run.Notes = "The run was cancelled before it finished.";
            await context.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError("Eval run {RunId} failed ({Failure})", runId, FailureCodes.Describe(ex));
            run.Status = "Failed";
            run.Notes = ex.Message;
            await context.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<McpEvalResult> EvaluateCaseAsync(
        int runId,
        string callerId,
        EvalCaseData evalCase,
        IReadOnlyDictionary<int, DataSource> dataSourcesById,
        McpSettingsData settings,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // Missing, no longer linked to the project, disabled or a migration write target: not evaluated, nothing runs. The
            // link is checked again right before this case's SQL (§1.13), so a source unlinked or disabled while the run is in
            // progress stops at the next case.
            if (!dataSourcesById.TryGetValue(evalCase.DataSourceId, out var dataSource)
                || !await IsLinkedAndReadableAsync(evalCase.ProjectId, dataSource.Id, ct))
            {
                return FailedResult(runId, evalCase.Id, null, McpEvalFailureTag.HarnessError, UnlinkedDataSourceNote, sw);
            }

            // Generate + execute (gold & generated) + fingerprint-compare — the reusable read-only core,
            // here with no extra context (behaviour-preserving). The candidate-lesson replay path calls the
            // SAME method with an extraContext suffix. Normal runs keep the default sampling temperature
            // (null → 0.1) so headline eval behaviour is unchanged; only replay forces temperature 0.
            var outcome = await GenerateExecuteCompareAsync(
                dataSource, evalCase.ProjectId, evalCase.Question, evalCase.GoldSql, evalCase.GoldResultFingerprint,
                null, settings, generationTemperature: null, callerId, ct);

            var failureTag = DetermineFailureTag(
                outcome.Passed, outcome.GeneratedTables, outcome.RelevantTables, outcome.GoldExec, outcome.GeneratedExec);
            var executionError = outcome.GeneratedExec.Success ? outcome.GoldExec.ErrorMessage : outcome.GeneratedExec.ErrorMessage;

            var judgeUsed = false;
            string? judgeVerdict = null;

            // OPTIONAL judge (§Optional): only for cosmetic-only diffs where both executed but the
            // fingerprints differ, and ONLY when explicitly enabled. When disabled the provider is
            // NEVER touched (no result data leaves the process — §1.11 / SC7).
            if (JudgeAllowed(settings) && !outcome.Passed && outcome.GoldExec.Success && outcome.GeneratedExec.Success)
            {
                judgeUsed = true;
                var judgeScope = new LlmRowDataScope(evalCase.ProjectId, [dataSource.Id], [LlmRowDataCategories.ResultRows]) { CallerId = callerId };
                judgeVerdict = await RunJudgeAsync(evalCase.Question, outcome.GoldExec, outcome.GeneratedExec, settings, judgeScope, ct);
            }

            sw.Stop();
            return new McpEvalResult
            {
                EvalRunId = runId,
                EvalCaseId = evalCase.Id,
                GeneratedSql = outcome.GeneratedSql,
                Passed = outcome.Passed,
                FailureTag = failureTag,
                ExecutionError = executionError,
                JudgeUsed = judgeUsed,
                JudgeVerdict = judgeVerdict,
                ResultRowCount = outcome.GeneratedExec.Success ? outcome.GeneratedExec.Rows.Count : null,
                ExecutionTimeMs = (int)sw.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Eval case {CaseId} in run {RunId} threw during evaluation ({Failure})", evalCase.Id, runId, FailureCodes.Describe(ex));
            // A thrown exception means the harness could not evaluate this case (infra/generation), NOT that
            // the model produced wrong SQL — tag it so it is excluded from the accuracy denominator.
            return FailedResult(runId, evalCase.Id, null, McpEvalFailureTag.HarnessError, ex.Message, sw);
        }
    }

    public async Task<CaseEvaluation> EvaluateCasePassesAsync(
        int dataSourceId,
        int projectId,
        string question,
        string goldSql,
        string? goldResultFingerprint,
        string? extraContext,
        CancellationToken ct)
    {
        var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId, ct);

        await using var context = await contextFactory.CreateDbContextAsync(ct);

        // Only through the project's live link to a source Beacon reads (§1.12, §1.13): the replay gate runs off-request, so
        // a case whose source was unlinked, disabled or made a write target since it was stored is not measurable, and
        // neither SQL nor an LLM call is made for it.
        var linkedSourceIds = context.ProjectDataSources
            .WhereReadable()
            .Where(x => x.ProjectId == projectId)
            .Select(x => x.DataSourceId);
        var dataSource = await context.DataSources
            .Where(x => x.Id == dataSourceId)
            .Where(x => linkedSourceIds.Contains(x.Id))
            .FirstOrDefaultAsync(ct);
        if (dataSource == null)
        {
            logger.LogInformation(
                "Replay case on data source {DataSourceId} (project {ProjectId}) not run: the data source is not linked to the project or not readable",
                dataSourceId, projectId);

            return new CaseEvaluation(false, false);
        }

        // Reuses the exact read-only generate+execute+compare core (SqlReadOnlyAstValidator + guardrail
        // via EvalReadOnlySqlExecutor) — no judge, no persistence. Safe for the replay gate (§1.5). Generation
        // is pinned to temperature 0 so a baseline↔candidate flip reflects the injected lesson, not sampling
        // noise (both the baseline and candidate replay generations run through here).
        var outcome = await GenerateExecuteCompareAsync(
            dataSource, projectId, question, goldSql, goldResultFingerprint, extraContext, settings,
            generationTemperature: 0.0m, ReplayCallerId, ct);

        // Measurable ONLY when both sides actually executed — a guardrail/AST rejection or a provider/
        // connection error makes the pass/fail meaningless, so the replay gate must exclude it rather than
        // treat it as a clean fail (false flip) or a clean pass turning into a fail (false regression).
        var measurable = outcome.GoldExec.Success && outcome.GeneratedExec.Success;
        return new CaseEvaluation(outcome.Passed, measurable);
    }

    public async Task<GoldSqlReplay> ReplayGoldSqlAsync(int dataSourceId, int? projectId, string sql, CancellationToken ct)
    {
        // A gold SQL replays only through a project's live link (§1.12): without a project nothing is sent.
        if (projectId is not { } replayProjectId)
        {
            logger.LogInformation("Gold SQL replay on data source {DataSourceId} did not run: it names no project", dataSourceId);

            return GoldSqlReplay.DidNotRun;
        }

        var settings = await settingsProvider.GetEffectiveSettingsAsync(replayProjectId, ct);

        // The executor an eval run executes a case's gold SQL with: the gate (read-only forced, the row security context
        // from the resolver), then the provider's read-only path (§1.5, §1.15). No generation, no judge. A person starts the
        // replay (a promotion), so the statement is in the execution log before it is sent, attributed to the caller, and
        // its row is closed with how it ended (§1.7); a row that cannot be written while the log is required stops it.
        try
        {
            // Only through the project's live link to a source Beacon reads: an unlinked, disabled or write-target source did
            // not run, and no statement is sent.
            if (!await IsLinkedAndReadableAsync(replayProjectId, dataSourceId, ct))
            {
                logger.LogInformation(
                    "Gold SQL replay on data source {DataSourceId} (project {ProjectId}) did not run: the data source is not linked to the project or not readable",
                    dataSourceId, replayProjectId);

                return GoldSqlReplay.DidNotRun;
            }

            var evalExecutor = new EvalReadOnlySqlExecutor(contextFactory, providerFactory, sqlGate, configuredDatabases, rowSecurityResolver, settings, executionAudit);
            var goldExec = await evalExecutor.ExecuteReadOnlyAsync(dataSourceId, sql, ct);
            if (!goldExec.Success)
            {
                // Refused by the gate or answered with an error: neither the SQL nor the error text is logged (§1.11).
                logger.LogInformation("Gold SQL replay on data source {DataSourceId} (project {ProjectId}) did not run", dataSourceId, projectId);

                return GoldSqlReplay.DidNotRun;
            }

            return new GoldSqlReplay(true, ResultSetFingerprint.Compute(goldExec.Rows));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // An unreachable, disabled or missing data source, the statement timeout, or an execution log row that could
            // not be written while the log is required: the SQL did not run now.
            logger.LogWarning(
                "Gold SQL replay on data source {DataSourceId} (project {ProjectId}) failed ({Failure})",
                dataSourceId, projectId, FailureCodes.Describe(ex));

            return GoldSqlReplay.DidNotRun;
        }
    }

    /// <summary>
    /// The reusable read-only core shared by the normal run and the replay-verification gate: run the
    /// SAME <see cref="IAskSqlPipeline"/> instance type that production `ask` runs (SC1) — generate,
    /// validate, repair, execute — via a per-case <see cref="EvalReadOnlySqlExecutor"/> (read-only forced,
    /// AST + guardrail applied on every execution, §1.5), then execute the gold SQL through that SAME
    /// executor and compare result-set fingerprints (with the frozen-gold-fingerprint fallback). Performs
    /// NO judge and NO persistence.
    /// </summary>
    private async Task<CaseOutcome> GenerateExecuteCompareAsync(
        DataSource dataSource,
        int projectId,
        string question,
        string goldSql,
        string? goldResultFingerprint,
        string? extraContext,
        McpSettingsData settings,
        decimal? generationTemperature,
        string callerId,
        CancellationToken ct)
    {
        var evalExecutor = new EvalReadOnlySqlExecutor(contextFactory, providerFactory, sqlGate, configuredDatabases, rowSecurityResolver, settings);
        evalExecutor.UseDataSource(dataSource);

        var outcome = await askSqlPipeline.RunAsync(
            llmProvider,
            dataSource.Id,
            projectId,
            question,
            settings,
            evalExecutor,
            new AskSqlPipelineOptions(
                ExtraContext: extraContext,
                GenerationTemperature: generationTemperature,
                AllowSelfConsistency: generationTemperature is null)
            {
                CallerId = callerId
            },
            ct);

        var goldExec = await evalExecutor.ExecuteReadOnlyAsync(dataSource.Id, goldSql, ct);
        var generatedExec = new ProviderQueryResult
        {
            Success = outcome.Execution?.IsSuccess ?? false,
            ErrorMessage = outcome.Execution?.ErrorMessage ?? outcome.ValidationError ?? outcome.SchemaValidationError,
            Rows = outcome.Execution?.Rows?.ToList() ?? []
        };

        // Gold fingerprint prefers a fresh execution; falls back to the frozen fingerprint captured
        // at promotion time when the gold SQL can no longer execute.
        var goldFingerprint = goldExec.Success
            ? ResultSetFingerprint.Compute(goldExec.Rows)
            : goldResultFingerprint;
        var generatedFingerprint = generatedExec.Success
            ? ResultSetFingerprint.Compute(generatedExec.Rows)
            : null;

        var passed = generatedExec.Success
            && goldFingerprint != null
            && generatedFingerprint == goldFingerprint;

        return new CaseOutcome(passed, outcome.FinalSql, outcome.TablesUsed, outcome.RelevantTables, goldExec, generatedExec);
    }

    private async Task<string?> RunJudgeAsync(
        string question,
        ProviderQueryResult goldExec,
        ProviderQueryResult generatedExec,
        McpSettingsData settings,
        LlmRowDataScope scope,
        CancellationToken ct)
    {
        var customPatterns = settings.CustomPiiPatterns.Count > 0 ? settings.CustomPiiPatterns : null;
        var goldText = RedactAndFormat(goldExec.Rows, customPatterns);
        var generatedText = RedactAndFormat(generatedExec.Rows, customPatterns);

        var systemPrompt = """
            You are a strict evaluator for a text-to-SQL system. You are given a question and two result
            sets (the GOLD/expected result and the GENERATED result). Sensitive values have been redacted.
            Decide whether the two result sets are semantically EQUIVALENT (they answer the question with
            the same data, ignoring column ordering, formatting, or cosmetic differences).
            Answer with exactly one word: EQUIVALENT or DIFFERENT, optionally followed by a short reason.
            """ + "\n" + PromptData.Rule;

        var userMessage = new StringBuilder()
            .Append("QUESTION: ").AppendLine(PromptData.Neutralise(question)).AppendLine()
            .AppendLine("GOLD RESULT (redacted):").AppendLine(PromptData.Fence("gold result", goldText)).AppendLine()
            .AppendLine("GENERATED RESULT (redacted):").AppendLine(PromptData.Fence("generated result", generatedText))
            .ToString();

        var request = new LlmRequest
        {
            SystemPrompt = systemPrompt,
            Messages = [new ChatMessage(ConversationRole.User, userMessage)],
            Temperature = 0.0m,
            MaxTokens = 256,
            Priority = LlmRequestPriority.Background,
            Operation = LlmOperations.EvalJudge
        };

        // The prompt carries (redacted) result rows: the request is logged as such.
        var response = await rowDataEgress.Track(llmProvider, scope).CompleteAsync(request, ct);
        return response.Content;
    }

    // Redacts PII columns via the existing guardrail detection, then renders a compact, capped textual
    // sample. Only the redacted, structural representation ever reaches the LLM (§1.6 / §1.11).
    private string RedactAndFormat(List<Dictionary<string, object?>> rows, List<string>? customPatterns)
    {
        if (rows.Count == 0)
        {
            return "(no rows)";
        }

        var columns = rows[0].Keys.ToList();
        var piiColumns = columns
            .Where(x => guardrailService.IsPiiColumn(x, customPatterns))
            .ToList();

        var builder = new StringBuilder();
        builder.Append("columns: ").AppendLine(string.Join(", ", columns));

        var shown = 0;
        foreach (var row in rows)
        {
            if (shown >= MaxJudgeRows)
            {
                builder.Append("... (").Append(rows.Count - MaxJudgeRows).AppendLine(" more rows)");
                break;
            }

            var safeRow = piiColumns.Count > 0 ? guardrailService.MaskPiiValues(row, piiColumns) : row;
            var cells = columns.Select(x => $"{x}={FormatCell(safeRow.GetValueOrDefault(x))}");
            builder.AppendLine(string.Join(" | ", cells));
            shown++;
        }

        return builder.ToString();
    }

    private static string FormatCell(object? value)
    {
        return value switch
        {
            null => "NULL",
            DBNull => "NULL",
            _ => value.ToString() ?? "NULL"
        };
    }

    private static McpEvalFailureTag DetermineFailureTag(
        bool passed,
        IReadOnlyList<string> generatedTables,
        IReadOnlyList<string> relevantTables,
        ProviderQueryResult goldExec,
        ProviderQueryResult generatedExec)
    {
        if (passed)
        {
            return McpEvalFailureTag.None;
        }

        if (ReferencesUnknownTable(generatedTables, relevantTables))
        {
            return McpEvalFailureTag.RetrievalFailure;
        }

        if (!generatedExec.Success || !goldExec.Success)
        {
            return McpEvalFailureTag.ExecutionError;
        }

        return McpEvalFailureTag.SqlReasoningFailure;
    }

    // A table the generated SQL touches that the smart-context retrieval never surfaced signals a
    // RETRIEVAL failure rather than a reasoning failure. Only meaningful when smart retrieval actually
    // populated RelevantTables — otherwise we cannot distinguish and fall through to reasoning.
    private static bool ReferencesUnknownTable(IReadOnlyList<string> generatedTables, IReadOnlyList<string> relevantTables)
    {
        if (relevantTables.Count == 0 || generatedTables.Count == 0)
        {
            return false;
        }

        var known = relevantTables
            .Select(LastSegment)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return generatedTables
            .Select(LastSegment)
            .Any(x => !known.Contains(x));
    }

    private static string LastSegment(string qualifiedName)
    {
        var idx = qualifiedName.LastIndexOf('.');
        return idx >= 0 ? qualifiedName[(idx + 1)..] : qualifiedName;
    }

    private static McpEvalResult FailedResult(
        int runId, int caseId, string? generatedSql, McpEvalFailureTag tag, string error, Stopwatch sw)
    {
        sw.Stop();
        return new McpEvalResult
        {
            EvalRunId = runId,
            EvalCaseId = caseId,
            GeneratedSql = generatedSql,
            Passed = false,
            FailureTag = tag,
            ExecutionError = error,
            ExecutionTimeMs = (int)sw.ElapsedMilliseconds
        };
    }

    // Whether the project links the data source now and Beacon reads it (not disabled, not a migration write target):
    // checked right before a case's or a replay's SQL (§1.12, §1.13).
    private async Task<bool> IsLinkedAndReadableAsync(int projectId, int dataSourceId, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        return await context.ProjectDataSources
            .WhereReadable()
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.DataSourceId == dataSourceId)
            .AnyAsync(ct);
    }

    // The run's note on the cases left out of execution accuracy, by kind and count only; null when every case was evaluated.
    private static string? RunNote(int total, int notRun, int harnessErrors)
    {
        var excluded = notRun + harnessErrors;
        if (excluded == 0)
        {
            return null;
        }

        var kinds = notRun > 0 && harnessErrors > 0
            ? $"{notRun} {NotRunReason}, {harnessErrors} harness/infrastructure error(s)"
            : notRun > 0 ? NotRunReason : "harness/infrastructure error";

        return excluded == total
            ? $"None of the {total} case(s) could be evaluated ({kinds}): the run has no execution accuracy."
            : $"{excluded} of {total} case(s) could not be evaluated ({kinds}) and are excluded from execution accuracy.";
    }

    private sealed class EvalCaseData
    {
        public int Id { get; init; }
        public int ProjectId { get; init; }
        public int DataSourceId { get; init; }
        public string Question { get; init; } = null!;
        public string GoldSql { get; init; } = null!;
        public string? GoldResultFingerprint { get; init; }
    }

    // The result of one read-only generate+execute+compare pass — everything the run needs to build an
    // McpEvalResult (failure tag, judge, row count) and everything the replay gate needs (Passed only).
    private sealed record CaseOutcome(
        bool Passed,
        string? GeneratedSql,
        IReadOnlyList<string> GeneratedTables,
        IReadOnlyList<string> RelevantTables,
        ProviderQueryResult GoldExec,
        ProviderQueryResult GeneratedExec);

    // The judge renders result-set rows into a prompt (§1.6/§1.11) — under the content lock it must never run
    // regardless of EnableEvalJudge, so every JudgeEnabled/gate read goes through this single check.
    private static bool JudgeAllowed(McpSettingsData settings) =>
        settings.EnableEvalJudge && ContentRetentionDecision.From(settings).RetainQueryContent;
}
