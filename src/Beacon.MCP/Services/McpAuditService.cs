using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Helpers;
using Beacon.Core.Mcp;
using Beacon.Core.SavedQueries;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Core.Services.Retention;
using Beacon.Core.Telemetry;
using Beacon.MCP.Discovery;
using Beacon.MCP.HostEndpoints;
using Beacon.MCP.SavedQueries;

namespace Beacon.MCP.Services;

internal sealed partial class McpAuditService(
    IDbContextFactory<BeaconContext> contextFactory,
    IMcpSettingsProvider settingsProvider,
    IHttpContextAccessor httpContextAccessor,
    IOptions<McpDeploymentOptions> deploymentOptions,
    ILogger<McpAuditService> logger,
    McpAuditOutcome outcome,
    IOptions<BeaconTelemetryOptions> telemetryOptions,
    ILoggerFactory loggerFactory,
    McpContentHasher contentHasher,
    IMcpStatementLog statementLog,
    IMcpAuditSealSchema? sealSchema = null,
    McpCallClient? callClient = null)
{
    internal const string McpSessionIdHeader = "Mcp-Session-Id";
    internal static readonly EventId ToolAuditedEvent = new(9100, "McpToolAudited");
    private const int MaxHeaderIdLength = 128;
    private const int MaxCallerNameLength = 200;
    private const int MaxClientNameLength = 100;
    private const int MaxClientVersionLength = 50;
    private const int MaxContentLength = 4000;
    private const int MaxTablesJsonLength = 4000;
    private const int MaxPurposeLength = 32;
    private const int MaxErrorClassLength = 64;
    internal const string InvalidToolName = "<invalid>";

    private readonly ILogger _auditLogger = loggerFactory.CreateLogger(BeaconTelemetry.AuditLogCategory);

    /// <summary>
    /// Writes the call's audit row (§1.7). <paramref name="httpStatusCode"/> and <paramref name="responseBytes"/> are a host
    /// endpoint tool's answer, given only when its endpoint was dispatched and answered.
    /// </summary>
    public async Task LogToolCallAsync(int? userId, string tool, string? parameters,
        int? dataSourceId, int? projectId, int executionTimeMs, int? resultRowCount, string? errorMessage,
        IReadOnlyList<string>? tables = null, CancellationToken ct = default, int? httpStatusCode = null, int? responseBytes = null)
    {
        var retainContent = false;

        // Minted here, before anything can fail, so the audit log event of a call whose row never got built still carries it.
        var correlationId = Guid.NewGuid().ToString("N");
        McpAuditLog? entry = null;
        var persisted = false;

        // An empty error is no error, on the row, in the log stream and in the metrics alike.
        errorMessage = string.IsNullOrEmpty(errorMessage) ? null : errorMessage;

        // The statements the call ran on data sources, recorded by the executors whatever the learning settings, taken
        // once: each goes on this row, on the success and the failure path alike (§9.5).
        var statements = statementLog.TakeAll();
        if (tables == null && statements.Count > 0)
        {
            tables = statements
                .SelectMany(x => x.Tables)
                .Where(x => !McpStatementTables.IsMarker(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (statements.Dropped > 0)
        {
            logger.LogWarning(
                "MCP tool {Tool} ran {DroppedCount} statements past the {MaxStatements} its audit row keeps; the row records how many it does not hold",
                BoundedToolName(tool),
                statements.Dropped,
                statements.Count);
        }

        try
        {
            // §1.7 — the audit row is written whatever happens here. A settings/cache failure must not lose the
            // row, so it resolves in its own try and fails CLOSED (structural form) rather than aborting the write.
            retainContent = await RetainsContentAsync(projectId, ct);

            string? loggedParameters;
            string? loggedErrorMessage;
            if (!retainContent)
            {
                loggedParameters = McpContentRedactor.StructuralAuditParameters(tool, parameters, tables);
                loggedErrorMessage = McpContentRedactor.ErrorClassOf(errorMessage);
            }
            else
            {
                loggedParameters = Truncate(parameters);
                loggedErrorMessage = Truncate(errorMessage);
            }

            // Minted by Beacon's bearer authentication from IMcpCallerMapper; token-supplied values are stripped there.
            var caller = httpContextAccessor.HttpContext?.User;
            var callerKind = caller?.FindFirst(McpCallerClaimTypes.CallerKind)?.Value;
            var callerHash = caller?.FindFirst(McpCallerClaimTypes.CallerHash)?.Value;

            // A configured system's name only: a user caller's name may be a person's, and the user is on the row already.
            var callerName = callerKind == nameof(McpCallerKind.System)
                ? Bounded(NullIfEmpty(caller?.FindFirst(McpCallerClaimTypes.CallerName)?.Value), MaxCallerNameLength)
                : null;
            var apiKeyId = int.TryParse(caller?.FindFirst(McpCallerClaimTypes.ApiKeyId)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedApiKeyId)
                ? parsedApiKeyId
                : (int?)null;

            var activity = Activity.Current;
            var headers = httpContextAccessor.HttpContext?.Request.Headers;
            var mcpSessionId = headers is null ? null : SanitizeHeaderId(headers[McpSessionIdHeader]);
            var requestIdHeader = deploymentOptions.Value.Audit?.RequestIdHeader;
            var upstreamRequestId = headers is null || string.IsNullOrEmpty(requestIdHeader)
                ? null
                : SanitizeHeaderId(headers[requestIdHeader]);

            entry = new McpAuditLog
            {
                UserId = userId,
                Tool = tool,
                Parameters = loggedParameters,
                DataSourceId = dataSourceId,
                ProjectId = projectId,
                ExecutionTimeMs = executionTimeMs,
                ResultRowCount = resultRowCount,
                ErrorMessage = loggedErrorMessage,
                CallerKind = callerKind,
                CallerHash = callerHash,
                CorrelationId = correlationId,
                TraceId = activity?.TraceId.ToHexString(),
                SpanId = activity?.SpanId.ToHexString(),
                McpSessionId = mcpSessionId,
                UpstreamRequestId = upstreamRequestId,
                ApiKeyId = apiKeyId,
                CallerName = callerName,
                ClientName = SanitizeClientInfo(callClient?.Name, MaxClientNameLength, ClientNamePattern()),
                ClientVersion = SanitizeClientInfo(callClient?.Version, MaxClientVersionLength, ClientVersionPattern()),
                HttpStatusCode = httpStatusCode,
                ResponseBytes = responseBytes,

                // Always written: calls with the same input can be matched whether or not the input itself is kept.
                ContentHash = contentHasher.Hash(parameters),
                Statements = StatementRows(statements, projectId, retainContent)
            };

            await using var context = await contextFactory.CreateDbContextAsync(ct);
            context.McpAuditLogs.Add(entry);
            await context.SaveChangesAsync(ct);
            persisted = true;
            outcome.Written = true;
        }
        catch (Exception ex)
        {
            // A schema the seal migration has not reached yet has no place for the seal: the row is written without it.
            persisted = entry != null && await WrittenWithoutSealAsync(entry, ex, tool, ct);
            if (persisted)
            {
                outcome.Written = true;
            }
            else
            {
                // §1.7 — audit logging is non-optional. Swallow so a transient DB issue doesn't fail the
                // tool call, but log at Error so a sustained audit-sink outage is operationally visible. The outcome
                // flag lets McpAuditCallToolFilter withhold the result when the deployment requires the audit.
                outcome.Failed = true;
                logger.LogError("Failed to log MCP audit entry for tool {Tool} ({Failure})", BoundedToolName(tool), FailureCodes.Describe(ex));
            }
        }

        EmitTelemetry(entry, correlationId, persisted, retainContent, tool, userId, projectId, dataSourceId, executionTimeMs,
            resultRowCount, errorMessage, parameters);
    }

    // After a failed write: when the database has the MCP audit table but not the seal columns (new code before the
    // migration), the row and its statements are written without the seal, as unsealed rows, and the row is kept. When it
    // has the seal columns but not the call-info columns, the row is written without its call info, sealed under the first
    // seal version, which does not cover it.
    private async Task<bool> WrittenWithoutSealAsync(McpAuditLog entry, Exception failure, string tool, CancellationToken ct)
    {
        if (sealSchema == null || failure is not (DbUpdateException or System.Data.Common.DbException))
        {
            return false;
        }

        try
        {
            if (await sealSchema.SealColumnsMissingAsync(ct) == true)
            {
                entry.Id = await sealSchema.WriteWithoutSealAsync(entry, ct);
                logger.LogWarning(
                    "MCP audit row {AuditId} for tool {Tool} was written without its seal: the database lacks the seal columns; apply the Beacon migrations",
                    entry.Id,
                    BoundedToolName(tool));

                return true;
            }

            if (await sealSchema.CallInfoColumnsMissingAsync(ct) != true)
            {
                return false;
            }

            entry.Id = await sealSchema.WriteWithoutCallInfoAsync(entry, ct);
            logger.LogWarning(
                "MCP audit row {AuditId} for tool {Tool} was written without its call info: the database lacks the call-info columns; apply the Beacon migrations",
                entry.Id,
                BoundedToolName(tool));

            return true;
        }
        catch (Exception ex)
        {
            logger.LogError("Failed to write the MCP audit entry for tool {Tool} without its seal ({Failure})", BoundedToolName(tool), FailureCodes.Describe(ex));

            return false;
        }
    }

    // The statement rows, and after them, when the call ran more statements than the log keeps, a marker row whose row
    // count is how many are not held: the row never reads as the whole of what the call ran when it is not.
    private List<McpAuditStatement> StatementRows(McpStatementsTaken statements, int? projectId, bool retainContent)
    {
        var rows = statements
            .Select(x => StatementRow(x, projectId, retainContent))
            .ToList();
        if (statements.Dropped > 0)
        {
            rows.Add(new McpAuditStatement
            {
                ProjectId = projectId,
                Purpose = McpStatementPurposes.Truncated,
                RowCount = statements.Dropped
            });
        }

        return rows;
    }

    // One statement as the audit keeps it: its keyed hash always, its text only while the project retains query content
    // (ContentRetentionInterceptor strips it again under the lock), the tables it names, rows, time and error class.
    private McpAuditStatement StatementRow(McpStatement statement, int? projectId, bool retainContent)
    {
        return new McpAuditStatement
        {
            ProjectId = projectId,
            DataSourceId = statement.DataSourceId,
            Purpose = Bounded(statement.Purpose, MaxPurposeLength)!,
            SqlHash = contentHasher.Hash(statement.Sql),
            Sql = retainContent ? statement.Sql : null,
            TablesJson = TablesJson(statement.Tables),
            RowCount = statement.RowCount,
            DurationMs = statement.DurationMs,
            ErrorClass = Bounded(statement.ErrorClass, MaxErrorClassLength)
        };
    }

    // A JSON array of the table names, as many as fit the column; when not all fit, the last entry says how many more
    // there are (McpStatementTables.More).
    internal static string? TablesJson(IReadOnlyList<string> tables)
    {
        if (tables.Count == 0)
        {
            return null;
        }

        var json = System.Text.Json.JsonSerializer.Serialize(tables);
        var kept = tables.Count;
        while (json.Length > MaxTablesJsonLength && kept > 0)
        {
            kept--;
            json = System.Text.Json.JsonSerializer.Serialize(tables
                .Take(kept)
                .Append(McpStatementTables.More(tables.Count - kept)));
        }

        return json;
    }

    private static string? Bounded(string? value, int maxLength) =>
        value?.Length > maxLength ? value[..maxLength] : value;

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrEmpty(value) ? null : value;

    private async Task<bool> RetainsContentAsync(int? projectId, CancellationToken ct)
    {
        try
        {
            var settings = await settingsProvider.GetEffectiveSettingsAsync(projectId ?? 0, ct);

            return ContentRetentionDecision.From(settings).RetainQueryContent;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Under Beacon:Mcp:Audit:RequireContent the deployment pins content retention on: an unreadable setting cannot
            // turn it off, so the row keeps its content (the content retention lock still applies at save).
            if (deploymentOptions.Value.Audit?.RequireContent == true)
            {
                logger.LogError(
                    "Content retention settings unavailable for project {ProjectId}; the audit keeps content because the deployment requires it ({Failure}).",
                    projectId,
                    FailureCodes.Describe(ex));

                return true;
            }

            logger.LogWarning("Content retention settings unavailable for project {ProjectId}; auditing structurally ({Failure}).", projectId, FailureCodes.Describe(ex));

            return false;
        }
    }

    // §1.11 — the Beacon.Audit event, span tags and metrics carry identifiers and counts only: never parameters, SQL,
    // question or the raw error (ErrorClassOf). The one exception is beacon.tool.input on the span, behind the double
    // opt-in CaptureContent AND the project's retain-content decision. Telemetry must never lose or fail the audit.
    private void EmitTelemetry(McpAuditLog? entry, string correlationId, bool persisted, bool retainContent, string tool, int? userId,
        int? projectId, int? dataSourceId, int executionTimeMs, int? resultRowCount, string? errorMessage,
        string? parameters)
    {
        try
        {
            var errorClass = McpContentRedactor.ErrorClassOf(errorMessage);
            var callerKind = entry?.CallerKind;
            var callerHash = entry?.CallerHash;
            var activity = Activity.Current;
            var traceId = entry?.TraceId ?? activity?.TraceId.ToHexString();
            var boundedTool = BoundedToolName(tool);
            var metricTool = MetricToolName(tool);

            _auditLogger.Log(
                LogLevel.Information,
                ToolAuditedEvent,
                "MCP tool audited: Tool={Tool} AuditId={AuditId} Persisted={Persisted} ProjectId={ProjectId} " +
                "DataSourceId={DataSourceId} UserId={UserId} ApiKeyId={ApiKeyId} CallerKind={CallerKind} " +
                "CallerHash={CallerHash} DurationMs={DurationMs} Rows={Rows} ErrorClass={ErrorClass} " +
                "CorrelationId={CorrelationId} TraceId={TraceId} McpSessionId={McpSessionId} UpstreamRequestId={UpstreamRequestId}",
                boundedTool,
                persisted ? entry?.Id : null,
                persisted,
                projectId,
                dataSourceId,
                userId,
                entry?.ApiKeyId,
                callerKind,
                callerHash,
                executionTimeMs,
                resultRowCount,
                errorClass,
                correlationId,
                traceId,
                entry?.McpSessionId,
                entry?.UpstreamRequestId);

            if (activity != null)
            {
                activity.SetTag(BeaconTelemetry.ProjectIdTag, projectId);
                activity.SetTag(BeaconTelemetry.DataSourceIdTag, dataSourceId);
                activity.SetTag(BeaconTelemetry.CallerKindTag, callerKind);
                activity.SetTag(BeaconTelemetry.CallerHashTag, callerHash);
                activity.SetTag(BeaconTelemetry.ResultRowsTag, resultRowCount);
                activity.SetTag(BeaconTelemetry.ErrorClassTag, errorClass);
                activity.SetTag(BeaconTelemetry.AuditPersistedTag, persisted);

                if (telemetryOptions.Value.CaptureContent && retainContent && parameters != null)
                {
                    activity.SetTag(BeaconTelemetry.ToolInputTag, Truncate(parameters));
                }
            }

            var toolTag = new KeyValuePair<string, object?>(BeaconTelemetry.ToolNameTag, metricTool);
            var callTags = new TagList
            {
                toolTag,
                { BeaconTelemetry.OutcomeTag, string.IsNullOrEmpty(errorMessage) ? BeaconTelemetry.OutcomeSuccess : BeaconTelemetry.OutcomeError }
            };

            if (!string.IsNullOrEmpty(errorClass))
            {
                callTags.Add(BeaconTelemetry.ErrorTypeTag, errorClass);
            }

            if (callerKind != null)
            {
                callTags.Add(BeaconTelemetry.CallerKindTag, callerKind);
            }

            BeaconTelemetry.ToolCalls.Add(1, callTags);

            if (resultRowCount.HasValue)
            {
                BeaconTelemetry.ToolRows.Record(resultRowCount.Value, toolTag);
            }

            if (!persisted)
            {
                BeaconTelemetry.AuditWriteFailures.Add(1, toolTag);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Failed to emit MCP audit telemetry for tool {Tool} ({Failure})", BoundedToolName(tool), FailureCodes.Describe(ex));
        }
    }

    // §1.11 — tool names can be caller-chosen (e.g. an unknown q_<anything> saved-query name), so the 9100/9101 LOG
    // fields only ever see a short, whitelisted name. Logs are not a cardinality problem, so this bound (charset +
    // length) is enough there. The DB row keeps the raw name.
    internal static string BoundedToolName(string? tool) =>
        tool != null && IsMatchOrFalse(ToolNamePattern(), tool) ? tool : InvalidToolName;

    // §1.11 — the gen_ai.tool.name METRIC tag is a cardinality risk a charset bound does not fix: a well-formed but
    // caller-chosen name (q_1, q_2, ... each a distinct saved-query name) would still open a new series per name.
    // The metric tag is instead drawn from a closed set: a built-in tool (the attribute tools plus the fixed
    // search_saved_queries/run_saved_query/search_api/call_api dispatcher names) keeps its own value; anything else
    // collapses to its prefix bucket (q_* / api_*) or, failing that, "<other>".
    internal const string OtherToolMetricTag = "<other>";
    internal const string SavedQueryToolMetricTag = "q_*";
    internal const string HostEndpointToolMetricTag = "api_*";

    private static readonly HashSet<string> KnownMetricToolNames = new(
        McpToolCatalog.Names
            .Append(SavedQueryToolService.SearchToolName)
            .Append(SavedQueryToolService.RunToolName)
            .Append(HostEndpointToolService.SearchToolName)
            .Append(HostEndpointToolService.CallToolName),
        StringComparer.Ordinal);

    internal static string MetricToolName(string? tool)
    {
        if (tool != null && KnownMetricToolNames.Contains(tool))
        {
            return tool;
        }

        if (tool != null && tool.StartsWith(SavedQueryToolRules.ToolNamePrefix, StringComparison.Ordinal))
        {
            return SavedQueryToolMetricTag;
        }

        if (tool != null && tool.StartsWith(HostEndpointToolDescriptor.ToolNamePrefix, StringComparison.Ordinal))
        {
            return HostEndpointToolMetricTag;
        }

        return OtherToolMetricTag;
    }

    private static string? Truncate(string? value) =>
        value?.Length > MaxContentLength ? value[..MaxContentLength] : value;

    // §1.11 — a caller-supplied id reaches the table (and later the log stream) only when it is short and in a
    // whitelisted charset; anything else is dropped rather than truncated, which blocks log injection.
    private static string? SanitizeHeaderId(string? value) =>
        value is { Length: > 0 and <= MaxHeaderIdLength } && IsMatchOrFalse(HeaderIdPattern(), value)
            ? value
            : null;

    // §1.11 — the client names itself: its name and version reach the table only when short and in a safe charset, and are
    // dropped otherwise, as a caller-supplied header id is.
    private static string? SanitizeClientInfo(string? value, int maxLength, Regex pattern) =>
        value is { Length: > 0 } && value.Length <= maxLength && IsMatchOrFalse(pattern, value)
            ? value
            : null;

    // A match timeout must never short-circuit the audit (§1.7): the value is treated as invalid.
    private static bool IsMatchOrFalse(Regex pattern, string value)
    {
        try
        {
            return pattern.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9._:\-]+\z", RegexOptions.None, matchTimeoutMilliseconds: 250)]
    private static partial Regex HeaderIdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_.:\-]{1,200}\z", RegexOptions.None, matchTimeoutMilliseconds: 250)]
    private static partial Regex ToolNamePattern();

    // Letters, digits, spaces and the punctuation client names use ("Claude Code", "@scope/agent", "vscode-mcp (insiders)").
    [GeneratedRegex(@"^[A-Za-z0-9 ._:/@+()\-]+\z", RegexOptions.None, matchTimeoutMilliseconds: 250)]
    private static partial Regex ClientNamePattern();

    // A version as clients write it ("1.2.3", "0.9.0-beta.1+build.5", "2026.11").
    [GeneratedRegex(@"^[A-Za-z0-9._+\-]+\z", RegexOptions.None, matchTimeoutMilliseconds: 250)]
    private static partial Regex ClientVersionPattern();
}
