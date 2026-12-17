using System.Data.Common;
using System.Text.Json;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Adapters;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.Helpers.File;
using Beacon.Core.Models;
using Beacon.Core.Models.Queries;
using Beacon.Core.Models.QueryExecutionHistory;
using Beacon.Core.Models.Recipients;
using Beacon.Core.Models.Subscriptions;
using Beacon.Core.Services.Security;
using Beacon.Core.Services.Validation;
using Beacon.Core.Validators;
using Beacon.Core.SavedQueries;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.SecurityAudit;
using Beacon.Core.RowSecurity;
using Beacon.Core.Worker;

namespace Beacon.Core.Services;

public interface IQueryService
{
    // ===== EXISTING METHODS (unchanged signatures for backward compatibility) =====
    Task<BaseResponse> CreateQuery(QueryData queryData, CancellationToken cancellationToken);

    Task<BaseResponse> UpdateQuery(QueryData queryData, CancellationToken cancellationToken);

    Task DeleteQuery(int queryId, CancellationToken cancellationToken);

    Task<PagedList<QueryData>> GetQueries(GetQueriesRequest request, CancellationToken cancellationToken);

    Task<QueryDetailsData> GetQueryDetails(int queryId, CancellationToken cancellationToken);

    Task<QueryResult> ExecuteQuery(int subscriptionId, CancellationToken cancellationToken);

    // ===== ENHANCED METHODS FOR CROSS-DATA-SOURCE FUNCTIONALITY =====
    Task<QueryExecutionResult> ExecuteQueryAdvanced(int queryId, string? finalQuery = null, List<ParameterValue>? parameters = null, CancellationToken cancellationToken = default);

    /// <summary><see cref="ExecuteQueryAdvanced(int, string?, List{ParameterValue}?, CancellationToken)"/> within a row limit of the caller's own.</summary>
    /// <param name="maxRows">The most rows one statement may return before the run fails, in place of
    /// <c>Beacon:Query:MaxExecutionRows</c> (a migration's own budget, <c>Beacon:Migrations:MaxRows</c>).</param>
    Task<QueryExecutionResult> ExecuteQueryAdvanced(int queryId, string? finalQuery, List<ParameterValue>? parameters, int maxRows, CancellationToken cancellationToken);

    Task<QueryStepResult> PreviewQueryStep(int queryId, int stepOrder, CancellationToken cancellationToken);

    Task<QueryStepResult> PreviewQueryStep(int queryId, int stepOrder, List<ParameterValue>? parameters, CancellationToken cancellationToken);

    /// <summary>
    /// One page of a query's result (steps summarised, final or single result paged): the saved query, or
    /// <paramref name="draft"/> when the editor sends its unsaved steps.
    /// </summary>
    Task<QueryPreviewResult> PreviewQuery(int queryId, QueryDraft? draft, ListRequest paging, CancellationToken cancellationToken);

    /// <summary>One page of a single step's result, run on its own; from <paramref name="draft"/> when given.</summary>
    Task<QueryPreviewResult> PreviewQueryStepPaged(int queryId, int stepOrder, List<ParameterValue>? parameters, QueryDraft? draft, ListRequest paging, CancellationToken cancellationToken);

    // Step management with data source context. These change one live step without a version or a review: refused
    // (409) while the approval workflow is on, and to be removed; save the query with UpdateQuery instead.
    [Obsolete(StepMutatorObsoleteMessage)]
    Task<BaseResponse> AddQueryStep(int queryId, QueryStepData stepData, CancellationToken cancellationToken);

    [Obsolete(StepMutatorObsoleteMessage)]
    Task<BaseResponse> UpdateQueryStep(int queryId, int stepOrder, QueryStepData stepData, CancellationToken cancellationToken);

    private const string StepMutatorObsoleteMessage =
        "Save the query with UpdateQuery, which versions the change and routes it through the approval workflow. Refused while the workflow is on; will be removed.";
}

public class QueryDetailsData
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public string? Description { get; set; }

    public DateTime CreatedTime { get; set; }

    public int TotalExecutions { get; set; }

    public int SentNotifications { get; set; }

    public List<QueryStepData> Steps { get; set; } = new();

    /// <summary>
    /// Final query to execute against the in-memory SQLite database with all step results loaded
    /// Uses @result1, @result2, etc. to reference previous step results
    /// </summary>
    public string? FinalQuery { get; set; }

    /// <summary>
    /// Data Source ID where the final query should be executed (for database engine context)
    /// If null, defaults to the first step's data source
    /// </summary>
    public int? FinalQueryDataSourceId { get; set; }

    /// <summary>
    /// AI Actor ID if this query is managed by an AI Actor, null if user-created
    /// </summary>
    public int? AiActorId { get; set; }

    /// <summary>
    /// Name of the AI Actor managing this query
    /// </summary>
    public string? AiActorName { get; set; }

    /// <summary>
    /// The query's active version: an editor sends it back as <see cref="QueryData.BaseVersionId"/> when it saves, so a save
    /// made on a version that is no longer active is refused. Null for a query never versioned.
    /// </summary>
    public int? ActiveVersionId { get; set; }

    /// <summary>
    /// Whether this query is locked from AI modifications
    /// </summary>
    public bool IsLocked { get; set; }

    /// <summary>Whether the query is exposed as the MCP tool <see cref="McpToolName"/> (<c>q_&lt;name&gt;</c>).</summary>
    public bool McpToolEnabled { get; set; }

    public string? McpToolName { get; set; }

    public string? McpToolDescription { get; set; }

    /// <summary>The approved active version an MCP tool call runs, or null when there is none.</summary>
    public int? McpToolRunnableVersionNumber { get; set; }

    /// <summary>Why the query cannot be an MCP tool right now, or null when it can.</summary>
    public string? McpToolIssue { get; set; }

    public List<SubscriptionListData> Subscriptions { get; set; } = new();

    public List<NotificationStatisticsEntry> NotificationHistory { get; set; } = new();

    // Execution Time Statistics
    public double AvgExecutionTimeMs { get; set; }

    public double MinExecutionTimeMs { get; set; }

    public double MaxExecutionTimeMs { get; set; }

    public List<ExecutionTimeDataPoint> ExecutionTimeHistory { get; set; } = new();

    /// <summary>
    /// Cross-data-source computed properties
    /// </summary>
    public bool IsMultiStep => Steps.Count > 1;

    public bool IsCrossDataSource => Steps.Select(s => s.DataSourceId).Distinct().Count() > 1;

    public bool IsCrossDatabase => Steps.Select(s => s.DatabaseEngineType).Distinct().Count() > 1;

    public List<string> DataSourceNames => Steps.Select(s => s.DataSourceName).Distinct().ToList();

    public List<DatabaseEngineType> DatabaseEngines => Steps
        .Where(s => s.DatabaseEngineType.HasValue)
        .Select(s => s.DatabaseEngineType!.Value)
        .Distinct()
        .ToList();

    /// <summary>
    /// Backward compatibility properties (map to first step)
    /// </summary>
    public string SqlValue => Steps.OrderBy(s => s.StepOrder).FirstOrDefault()?.SqlValue ?? "";

    public string DataSourceName => Steps.OrderBy(s => s.StepOrder).FirstOrDefault()?.DataSourceName ?? "";

    public List<QueryParameterData> Parameters => Steps.OrderBy(s => s.StepOrder).FirstOrDefault()?.Parameters.Select(p => new QueryParameterData
    {
        Name = p.Name,
        Type = p.Type,
        Description = p.Description ?? "",
        Placeholder = p.Placeholder ?? ""
    }).ToList() ?? new();
}

public class NotificationStatisticsEntry
{
    public DateTime Date { get; set; }
    public int TotalExecutions { get; set; }
    public int SuccessfulNotifications { get; set; }
    public int FailedExecutions { get; set; }
    public double SuccessRate => TotalExecutions > 0 ? (double)SuccessfulNotifications / TotalExecutions * 100 : 0;
}

public class SubscriptionListData
{
    public int SubscriptionId { get; set; }

    public DateTime CreatedTime { get; set; }
    public string Name { get; set; }

    public string Subscribers { get; set; }

    public string CronExpression { get; set; }
}

public record GetQueriesRequest : ListRequest
{
    /// <summary>
    /// Where the caller may read: the list keeps the queries one of these projects holds every source of. Required, so
    /// no caller lists every query by leaving it out; <see cref="ProjectSet.All"/> is an explicit choice.
    /// </summary>
    public required ProjectSet Readable { get; init; }

    public int? QueryId { get; init; }

    public int? DataSourceId { get; init; }

    public string? QueryName { get; init; }

    /// <summary>
    /// Filter by folder ID. Null means show all queries regardless of folder. Use -1 to show only root-level queries (no folder).
    /// </summary>
    public int? FolderId { get; init; }

    /// <summary>
    /// Search term to filter queries by name (case-insensitive partial match).
    /// </summary>
    public string? SearchTerm { get; init; }
}

/// <summary>
/// Stored and drafted queries. Every statement it runs on a data source — previews, subscription runs, the AI actor's and
/// migrations' reads — goes through <see cref="GatedSqlRunner"/> (the shared execution gate, then the provider's read-only
/// path), capped in the SQL at <see cref="ExecutionRowCeiling"/> rows; a final query joins the step results in Beacon's
/// in-memory SQLite store behind the same gate. A step's SQL passes <see cref="IStepSqlSaveCheck"/> before it is stored.
/// </summary>
internal partial class QueryService(
    IDbContextFactory<BeaconContext> contextFactory,
    IManualQueryExecutionLogger queryExecutionLogger,
    ILogger<QueryService> logger,
    ILoggerFactory loggerFactory,
    IQueryVersionService queryVersionService,
    BeaconConfiguration beaconConfiguration,
    IBeaconUserContext userContext,
    SqlReadOnlyAstValidator readOnlyAstValidator,
    IBeaconActorAccessor actorAccessor,
    IExecutionAccessCheck executionAccess,
    IRowSecurityResolver rowSecurityResolver,
    ISqlExecutionGate gate,
    GatedSqlRunner sqlRunner,
    IStepSqlSaveCheck saveCheck,
    IQueryGuardrailService guardrail,
    ISharedSourceSettings sharedSourceSettings,
    IOptions<QueryExecutionOptions> queryOptions,
    TimeProvider timeProvider,
    ISecurityAuditRecorder securityAudit,
    IBeaconScheduler? scheduler = null) : IQueryService
{
    /// <summary>The most rows one statement may return before its run fails (<c>Beacon:Query:MaxExecutionRows</c>). Settable for tests.</summary>
    internal int ExecutionRowCeiling { get; init; } = queryOptions.Value.MaxExecutionRows;

    /// <summary>How long a final query may run on the in-memory join store (<c>Beacon:Query:StatementTimeoutSeconds</c>). Settable for tests.</summary>
    internal int FinalQueryTimeoutSeconds { get; init; } = queryOptions.Value.StatementTimeoutSeconds;

    /// <summary>The most bytes a final query's result may hold while it is read (<c>Beacon:Query:MaxResultBytes</c>). Settable for tests.</summary>
    internal long FinalQueryMaxResultBytes { get; init; } = queryOptions.Value.MaxResultBytes;

    /// <summary>
    /// Creates a query from <paramref name="queryData"/> after the checks of a save. With the approval workflow on, its SQL
    /// waits for approval like an edit's: the query is created with nothing live (no steps, no final query) and its content
    /// submitted as its first version, so nothing runs until a second person approves it.
    /// </summary>
    public async Task<BaseResponse> CreateQuery(QueryData queryData, CancellationToken cancellationToken)
    {
        await ValidateNewQueryAsync(queryData, cancellationToken);

        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);

        if (beaconConfiguration.ApprovalWorkflow.Enabled)
        {
            await queryVersionService.SubmitNewQueryAsync(
                new Query
                {
                    Name = queryData.Name,
                    Description = queryData.Description,
                    OwnerUserId = actor.UserId,
                    CreatedByUserId = actor.UserId
                },
                queryData,
                new QueryChangeSubmission(actor.UserId, userContext.DisplayName, "UserEdit", "New query", "New query submitted for approval"),
                cancellationToken);

            return new BaseResponse
            {
                Message = NewQuerySubmittedMessage,
                Success = true
            };
        }

        await StoreLiveQueryAsync(queryData, actor.UserId, cancellationToken);

        return new BaseResponse
        {
            Message = "Saved successfully",
            Success = true
        };
    }

    /// <summary>
    /// Runs given, unsaved steps once (<see cref="QueryExecutionPreviewService"/>, a migration's read): checked as a save
    /// checks them, then run as detached entities through <see cref="ExecuteQuerySteps"/>, the path a saved query runs on.
    /// Nothing is stored: no query is created to run them, so none is left behind, and nothing between the check and the
    /// run can change them.
    /// </summary>
    public async Task<QueryExecutionResult> ExecuteTemporaryQuery(
        QueryData queryData,
        List<ParameterValue>? parameters,
        int? maxRows,
        CancellationToken cancellationToken)
    {
        await ValidateNewQueryAsync(queryData, cancellationToken);

        var query = new Query
        {
            Name = queryData.Name,
            Description = queryData.Description,
            FinalQuery = queryData.FinalQuery,
            Steps = await BuildDraftSteps(0, queryData.Steps, cancellationToken)
        };

        return await ExecuteQuerySteps(query, query.FinalQuery, parameters, null, null, cancellationToken, maxRows);
    }

    public async Task DeleteQuery(int queryId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var query = await context.Queries
            .Include(x => x.Steps)
                .ThenInclude(s => s.Parameters)
            .Include(x => x.Subscriptions)
            .Where(x => x.Id == queryId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Query {queryId} not found.");

        // Archive the query
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        query.Archive();
        query.RecordChangeBy(actor, timeProvider);

        // Cascade-archive all subscriptions
        foreach (var subscription in query.Subscriptions)
        {
            subscription.Archive();
            subscription.RecordChangeBy(actor, timeProvider);
        }

        // Archive all steps and their parameters
        foreach (var step in query.Steps)
        {
            foreach (var param in step.Parameters)
            {
                context.QueryStepParameters.Remove(param);
            }
            context.QuerySteps.Remove(step);
        }

        var subscriptionIds = query.Subscriptions
            .Select(x => x.Id)
            .ToList();
        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.QueryArchived)
                .On(SecurityAuditResources.Query, queryId)
                .With(new SecurityAuditDetails().Add("subscriptionIds", subscriptionIds)),
            cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        // The archive is committed before the jobs are removed, as deleting one subscription does: Beacon's store and the
        // scheduler's share no transaction, and an archived subscription's job finds nothing to run if a removal fails.
        // Without a scheduler (a host that registers none) there is no job to remove.
        if (scheduler == null)
        {
            return;
        }

        foreach (var subscriptionId in subscriptionIds)
        {
            await scheduler.Remove(subscriptionId, query.Name);
        }
    }

    public async Task<PagedList<QueryData>> GetQueries(GetQueriesRequest request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var results = await context.Queries
            .WhereAllSourcesInOneProject(context, request.Readable, x => x.Steps.Select(y => y.DataSourceId), x => x.OwnerUserId)
            .WhereIf(request.QueryId.HasValue, x => x.Id == request.QueryId)
            .WhereIf(request.QueryName != null, x => x.Name == request.QueryName)
            .WhereIf(request.DataSourceId.HasValue, x => x.Steps.Any(s => s.DataSourceId == request.DataSourceId))
            .WhereIf(request.FolderId.HasValue && request.FolderId.Value == -1, x => x.FolderId == null)
            .WhereIf(request.FolderId.HasValue && request.FolderId.Value != -1, x => x.FolderId == request.FolderId.Value)
            .WhereIf(!string.IsNullOrWhiteSpace(request.SearchTerm), x => x.Name.ToLower().Contains(request.SearchTerm!.ToLower()))
            .Select(x =>
                new QueryData
                {
                    QueryId = x.Id,
                    SubscriptionsCount = x.Subscriptions.Count,
                    CreatedTime = x.CreatedTime,
                    Name = x.Name,
                    Description = x.Description,
                    FolderId = x.FolderId,
                    FolderPath = x.Folder != null ? x.Folder.Path : null,
                    AiActorId = x.AiActorId,
                    AiActorName = x.AiActor != null ? x.AiActor.Name : null,
                    Steps = x.Steps.OrderBy(s => s.StepOrder).Select(s => new QueryStepData
                    {
                        StepId = s.Id,
                        StepOrder = s.StepOrder,
                        Name = s.Name ?? $"Step {s.StepOrder}",
                        Description = s.Description,
                        SqlValue = s.SqlValue,
                        DataSourceId = s.DataSourceId,
                        DataSourceName = s.DataSource.Name,
                        DatabaseEngineType = s.DataSource.DatabaseEngineType,
                        Parameters = s.Parameters.Select(p => new QueryStepParameterData
                        {
                            Name = p.Name,
                            Type = p.Type,
                            Description = p.Description,
                            Placeholder = p.Placeholder
                        }).ToList()
                    }).ToList()
                })
            .ToPagedListAsync(request, cancellationToken, defaultSort: "-createdTime", tiebreaker: "queryId");

        return results;
    }

    public async Task<QueryDetailsData> GetQueryDetails(int queryId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var result = await context.Queries
            .AsSplitQuery()
            .Where(x => x.Id == queryId)
            .Select(x =>
                new QueryDetailsData
                {
                    Id = x.Id,
                    CreatedTime = x.CreatedTime,
                    Name = x.Name,
                    Description = x.Description,
                    FinalQuery = x.FinalQuery,
                    AiActorId = x.AiActorId,
                    AiActorName = x.AiActor != null ? x.AiActor.Name : null,
                    ActiveVersionId = x.ActiveVersionId,
                    IsLocked = x.IsLocked,
                    McpToolEnabled = x.McpToolEnabled,
                    McpToolName = x.McpToolName,
                    McpToolDescription = x.McpToolDescription,
                    TotalExecutions = x.Subscriptions.Sum(y => y.QueryExecutionHistory.Count),
                    SentNotifications = x.Subscriptions.Sum(y => y.QueryExecutionHistory.Count(z => z.NotificationStatus == NotificationStatus.NotificationSent)),
                    Steps = x.Steps.OrderBy(s => s.StepOrder).Select(s => new QueryStepData
                    {
                        StepId = s.Id,
                        StepOrder = s.StepOrder,
                        Name = s.Name ?? $"Step {s.StepOrder}",
                        Description = s.Description,
                        SqlValue = s.SqlValue,
                        DataSourceId = s.DataSourceId,
                        DataSourceName = s.DataSource.Name,
                        DatabaseEngineType = s.DataSource.DatabaseEngineType,
                        Parameters = s.Parameters.Select(p => new QueryStepParameterData
                        {
                            Name = p.Name,
                            Type = p.Type,
                            Description = p.Description,
                            Placeholder = p.Placeholder
                        }).ToList()
                    }).ToList(),
                    Subscriptions = x.Subscriptions.Select(y =>
                        new SubscriptionListData
                        {
                            SubscriptionId = y.Id,
                            Name = y.Query.Name,
                            CronExpression = y.CronExpression,
                            CreatedTime = y.CreatedTime,
                            Subscribers = y.Recipients.Select(r => r.Name).ToJson()
                        }).ToList()
                }).SingleAsync(cancellationToken);

        // Get notification history for the last 30 days
        var cutoffDate = DateTime.UtcNow.AddDays(-30);
        var notificationHistory = await context.QueryExecutionHistory
            .Where(x => x.Subscription.QueryId == queryId && x.CreatedTime >= cutoffDate)
            .GroupBy(x => x.CreatedTime.Date)
            .Select(x => new NotificationStatisticsEntry
            {
                Date = x.Key,
                TotalExecutions = x.Count(),
                SuccessfulNotifications = x.Count(y => y.NotificationStatus == NotificationStatus.NotificationSent),
                FailedExecutions = x.Count(y => y.NotificationStatus != NotificationStatus.NotificationSent)
            })
            .OrderBy(x => x.Date)
            .ToListAsync(cancellationToken);

        result.NotificationHistory = notificationHistory;

        var runnableVersion = await SavedQueryRunnableVersion.ForQuery(context, queryId, SavedQueryRunnableVersion.RequiresApprovedHash(beaconConfiguration))
            .FirstOrDefaultAsync(cancellationToken);
        result.McpToolRunnableVersionNumber = runnableVersion?.VersionNumber;
        result.McpToolIssue = await SavedQueryRunnableVersion.InspectIssueAsync(context, runnableVersion, cancellationToken);

        // Get execution time statistics for this query (all subscriptions, only successful executions)
        var executionTimeStats = await context.QueryExecutionHistory
            .Where(x => x.Subscription.QueryId == queryId && x.ExecutionTimeMs > 0)
            .GroupBy(x => 1)
            .Select(x => new
            {
                AvgExecutionTimeMs = x.Average(y => y.ExecutionTimeMs),
                MinExecutionTimeMs = x.Min(y => y.ExecutionTimeMs),
                MaxExecutionTimeMs = x.Max(y => y.ExecutionTimeMs)
            })
            .FirstOrDefaultAsync(cancellationToken);

        // Get execution time history (last 30 days, grouped by date, only successful executions)
        var executionTimeHistory = await context.QueryExecutionHistory
            .Where(x => x.Subscription.QueryId == queryId && x.CreatedTime >= cutoffDate && x.ExecutionTimeMs > 0)
            .GroupBy(x => x.CreatedTime.Date)
            .Select(x => new ExecutionTimeDataPoint
            {
                Date = x.Key,
                AvgExecutionTimeMs = x.Average(y => y.ExecutionTimeMs),
                MinExecutionTimeMs = x.Min(y => y.ExecutionTimeMs),
                MaxExecutionTimeMs = x.Max(y => y.ExecutionTimeMs)
            })
            .OrderBy(x => x.Date)
            .ToListAsync(cancellationToken);

        result.AvgExecutionTimeMs = executionTimeStats?.AvgExecutionTimeMs ?? 0;
        result.MinExecutionTimeMs = executionTimeStats?.MinExecutionTimeMs ?? 0;
        result.MaxExecutionTimeMs = executionTimeStats?.MaxExecutionTimeMs ?? 0;
        result.ExecutionTimeHistory = executionTimeHistory;

        return result;
    }

    // The checks a new query's steps and final query pass before anything is written; the legacy single-step form (no
    // steps, the SQL on the query itself) becomes its one step.
    private async Task ValidateNewQueryAsync(QueryData queryData, CancellationToken cancellationToken)
    {
        // Ensure backward compatibility - if no steps, create one from the legacy properties
        if (!queryData.Steps.Any())
        {
            QueryValidator.CheckForFlaggedWords(queryData.SqlValue, readOnlyAstValidator.MaxSqlChars);
            QueryValidator.CheckForParameters(queryData.SqlValue, queryData.Parameters);

            queryData.Steps.Add(new QueryStepData
            {
                StepOrder = 1,
                Name = "Step 1",
                SqlValue = queryData.SqlValue,
                DataSourceId = queryData.DataSourceId,
                DataSourceName = queryData.DataSourceName ?? "",
                DatabaseEngineType = DatabaseEngineType.PostgreSQL, // Will be set correctly from database
                Parameters = queryData.Parameters.Select(p => new QueryStepParameterData
                {
                    Name = p.Name,
                    Type = p.Type,
                    Description = p.Description,
                    Placeholder = p.Placeholder
                }).ToList()
            });
        }

        // Validate all steps
        foreach (var step in queryData.Steps)
        {
            QueryValidator.CheckForFlaggedWords(step.SqlValue, readOnlyAstValidator.MaxSqlChars);
            CheckStepParameters(step);
        }

        ValidateFinalQuery(queryData.FinalQuery);

        await EnsureStepsPassTheGateAsync(queryData.Steps, cancellationToken);
    }

    // The step's parameters as a save requires them: each placeholder {identifier}, distinct, and present in the SQL.
    private static void CheckStepParameters(QueryStepData step)
    {
        QueryValidator.CheckForParameters(step.SqlValue, step.Parameters.Select(p => new QueryParameterData
        {
            Name = p.Name,
            Type = p.Type,
            Description = p.Description ?? "",
            Placeholder = p.Placeholder ?? ""
        }).ToList());
    }

    // The query with its steps live, owned and created by ownerUserId (the caller).
    private async Task StoreLiveQueryAsync(QueryData queryData, string? ownerUserId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // Build the full object graph (query + steps + parameters via navigation
        // collections) so EF assigns the generated keys in a single SaveChanges.
        var query = new Query
        {
            Name = queryData.Name,
            Description = queryData.Description,
            FinalQuery = queryData.FinalQuery,
            OwnerUserId = ownerUserId,
            CreatedByUserId = ownerUserId,
            Steps = queryData.Steps
                .Select(x =>
                    new QueryStep
                    {
                        QueryId = 0, // Fixed up from the Steps navigation on save
                        DataSourceId = x.DataSourceId,
                        StepOrder = x.StepOrder,
                        Name = x.Name,
                        Description = x.Description,
                        SqlValue = x.SqlValue,
                        Parameters = ParameterEntityFactory.CreateQueryStepParameters(x.Parameters, 0)
                    })
                .ToList()
        };

        context.Queries.Add(query);
        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// A saved final query runs against the in-memory SQLite join store, so it must pass the execution gate (§1.5) in the
    /// form that runs — after <c>@resultN</c> translation — before it is persisted. Empty means "no final query", the same
    /// test both execution paths use. A nested block comment is refused first: SQLite ends a block comment at its first
    /// <c>*/</c> while the gate's parser nests them, so such text can hide a second statement from the gate. SQLite's own
    /// single-statement check needs the tables, which do not exist at save time; it runs again, with the nested-comment
    /// check, when the query executes.
    /// </summary>
    private void ValidateFinalQuery(string? finalQuery)
    {
        if (string.IsNullOrEmpty(finalQuery))
        {
            return;
        }

        var translated = InMemoryDatabaseManager.TranslateResultReferences(finalQuery);
        if (InMemoryDatabaseManager.HasNestedBlockComment(translated))
        {
            throw new InvalidOperationException($"Final query rejected: {InMemoryDatabaseManager.NestedBlockCommentRejection}");
        }

        var report = gate.Evaluate(JoinGateRequest(translated, null));
        if (report.Blocked)
        {
            throw new InvalidOperationException($"Final query rejected: {report.BlockReason}");
        }
    }

    // Every step's SQL passes the save check (IStepSqlSaveCheck) before anything is written.
    private async Task EnsureStepsPassTheGateAsync(IEnumerable<QueryStepData> steps, CancellationToken cancellationToken)
    {
        foreach (var step in steps)
        {
            var placeholders = step.Parameters
                .Select(x => x.Placeholder)
                .Where(x => !string.IsNullOrEmpty(x))
                .Select(x => x!)
                .ToList();
            var rejection = await saveCheck.RejectionAsync(step.DataSourceId, step.SqlValue, placeholders, cancellationToken);
            if (rejection != null)
            {
                throw new InvalidOperationException(rejection);
            }
        }
    }

    // The statement that joins step results on the in-memory SQLite store: the gate's read-only stages and the run's row
    // cap (rowCeiling, a migration's own budget, else ExecutionRowCeiling) plus one, no cross-database rule (it reaches
    // nothing else) and no row filter (it reads only step results, each resolved for its own source), PII detected in its
    // text when a run masks.
    private SqlGateRequest JoinGateRequest(string sql, McpSettingsData? pii, int? rowCeiling = null)
    {
        return new SqlGateRequest(
            sql,
            nameof(DatabaseEngineType.SQLite),
            EnforceReadOnly: true,
            DetectPii: pii?.EnablePiiDetection ?? false,
            CustomPiiPatterns: pii is { CustomPiiPatterns.Count: > 0 } ? pii.CustomPiiPatterns : null,
            Catalog: null,
            BlockOnSchemaFailure: false,
            LintContext: null,
            EnableSemanticLint: false,
            MaxRows: (rowCeiling ?? ExecutionRowCeiling) + 1,
            RowSecurity: RowSecurityContext.NotApplicable(RowSecurityContext.InMemoryJoinReason))
        {
            InMemoryJoin = true
        };
    }
}
