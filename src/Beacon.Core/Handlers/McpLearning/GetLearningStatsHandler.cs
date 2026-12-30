using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;

namespace Beacon.Core.Handlers.McpLearning;

internal sealed class GetLearningStatsHandler(IDbContextFactory<BeaconContext> contextFactory, IProjectAccessEvaluator projectAccess)
    : IRequestHandler<GetLearningStatsQuery, LearningStatsResult>
{
    public async Task<LearningStatsResult> HandleAsync(GetLearningStatsQuery request, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var last7Days = now.AddDays(-7);
        var last30Days = now.AddDays(-30);

        // Run signal stats, pattern stats, and patch stats in parallel using separate contexts
        // Signals, patterns and patches of the projects the caller may read; a signal without a project is an Admin's.
        var readable = (await projectAccess.GetScopeAsync(cancellationToken)).For(ProjectAction.Read);
        var signalStatsTask = GetSignalStatsAsync(request.ProjectId, readable, last7Days, last30Days, cancellationToken);
        var patternStatsTask = GetPatternStatsAsync(request.ProjectId, readable, cancellationToken);
        var patchStatsTask = GetPatchStatsAsync(request.ProjectId, readable, cancellationToken);
        var problemTablesTask = GetProblemTablesAsync(request.ProjectId, readable, cancellationToken);

        await Task.WhenAll(signalStatsTask, patternStatsTask, patchStatsTask, problemTablesTask);

        var (totalSignals, signals7d, signals30d, successRate) = signalStatsTask.Result;
        var (patternsApproved, patternsPending, patternsRejected) = patternStatsTask.Result;
        var (patchesApplied, patchesProposed) = patchStatsTask.Result;

        return new LearningStatsResult
        {
            TotalSignals = totalSignals,
            Signals7d = signals7d,
            Signals30d = signals30d,
            SuccessRate = successRate,
            PatternsApproved = patternsApproved,
            PatternsPending = patternsPending,
            PatternsRejected = patternsRejected,
            PatchesApplied = patchesApplied,
            PatchesProposed = patchesProposed,
            ProblemTables = problemTablesTask.Result
        };
    }

    private async Task<(int Total, int Last7d, int Last30d, double SuccessRate)> GetSignalStatsAsync(
        int? projectId, ProjectSet readable, DateTime last7Days, DateTime last30Days, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var query = context.McpQuerySignals
            .WhereProjectIn(readable, x => x.ProjectId);
        if (projectId.HasValue) query = query.Where(s => s.ProjectId == projectId.Value);

        var counts = await query
            .GroupBy(x => 1)
            .Select(x =>
                new
                {
                    Total = x.Count(),
                    Last7d = x.Count(y => y.CreatedTime >= last7Days),
                    Last30d = x.Count(y => y.CreatedTime >= last30Days),
                    Successful = x.Count(y => y.IsSuccessful)
                })
            .FirstOrDefaultAsync(ct);

        var total = counts?.Total ?? 0;
        var last7d = counts?.Last7d ?? 0;
        var last30d = counts?.Last30d ?? 0;
        var rate = total > 0 ? (double)counts!.Successful / total : 0;

        return (total, last7d, last30d, rate);
    }

    private async Task<(int Approved, int Pending, int Rejected)> GetPatternStatsAsync(int? projectId, ProjectSet readable, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var query = context.McpLearnedPatterns
            .WhereProjectIn(readable, x => x.ProjectId);
        if (projectId.HasValue) query = query.Where(p => p.ProjectId == projectId.Value);

        var counts = await query
            .GroupBy(x => 1)
            .Select(x =>
                new
                {
                    Approved = x.Count(y => y.Status == McpPatternStatus.Approved || y.Status == McpPatternStatus.AutoApproved),
                    Pending = x.Count(y => y.Status == McpPatternStatus.Pending),
                    Rejected = x.Count(y => y.Status == McpPatternStatus.Rejected)
                })
            .FirstOrDefaultAsync(ct);

        var approved = counts?.Approved ?? 0;
        var pending = counts?.Pending ?? 0;
        var rejected = counts?.Rejected ?? 0;

        return (approved, pending, rejected);
    }

    private async Task<(int Applied, int Proposed)> GetPatchStatsAsync(int? projectId, ProjectSet readable, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var query = context.McpDocumentationPatches
            .WhereProjectIn(readable, x => x.ProjectId);
        if (projectId.HasValue) query = query.Where(p => p.ProjectId == projectId.Value);

        var counts = await query
            .GroupBy(x => 1)
            .Select(x =>
                new
                {
                    Applied = x.Count(y => y.Status == McpDocPatchStatus.Applied),
                    Proposed = x.Count(y => y.Status == McpDocPatchStatus.Proposed)
                })
            .FirstOrDefaultAsync(ct);

        var applied = counts?.Applied ?? 0;
        var proposed = counts?.Proposed ?? 0;

        return (applied, proposed);
    }

    private async Task<List<ProblemTableEntry>> GetProblemTablesAsync(int? projectId, ProjectSet readable, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var query = context.McpQuerySignals
            .WhereProjectIn(readable, x => x.ProjectId);
        if (projectId.HasValue) query = query.Where(s => s.ProjectId == projectId.Value);

        var problemTables = await query
            .Where(s => s.TablesUsed != null)
            .GroupBy(s => s.TablesUsed!)
            .Select(g => new
            {
                Tables = g.Key,
                Total = g.Count(),
                Errors = g.Count(s => !s.IsSuccessful)
            })
            .Where(g => g.Total >= 3)
            .OrderByDescending(g => (double)g.Errors / g.Total)
            .Take(10)
            .ToListAsync(ct);

        return problemTables.Select(t => new ProblemTableEntry
        {
            TablesUsed = t.Tables,
            TotalQueries = t.Total,
            ErrorCount = t.Errors,
            ErrorRate = (double)t.Errors / t.Total
        }).ToList();
    }
}

public record GetLearningStatsQuery : IRequest<LearningStatsResult>, IProjectFilteredRequest
{
    [ProjectScopeExempt("filter only: the list is scope-filtered")]
    public int? ProjectId { get; init; }
}

public record LearningStatsResult
{
    public int TotalSignals { get; init; }
    public int Signals7d { get; init; }
    public int Signals30d { get; init; }
    public double SuccessRate { get; init; }
    public int PatternsApproved { get; init; }
    public int PatternsPending { get; init; }
    public int PatternsRejected { get; init; }
    public int PatchesApplied { get; init; }
    public int PatchesProposed { get; init; }
    public List<ProblemTableEntry> ProblemTables { get; init; } = [];
}

public record ProblemTableEntry
{
    public string TablesUsed { get; init; } = "";
    public int TotalQueries { get; init; }
    public int ErrorCount { get; init; }
    public double ErrorRate { get; init; }
}
