using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Authorization;
using Beacon.Core.Models;

namespace Beacon.Core.Handlers.McpEval;

/// <summary>Lists eval runs (most recent first), optionally scoped to a project.</summary>
internal sealed class GetEvalRunsHandler(IDbContextFactory<BeaconContext> contextFactory)
    : IRequestHandler<GetEvalRunsQuery, List<EvalRunListItem>>
{
    public async Task<List<EvalRunListItem>> HandleAsync(GetEvalRunsQuery request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var query = context.McpEvalRuns.AsQueryable();
        if (request.ProjectId.HasValue)
        {
            query = query.Where(x => x.ProjectId == request.ProjectId.Value);
        }

        return await query
            .OrderByDescending(x => x.CreatedTime)
            .Take(Math.Clamp(request.Take ?? 50, 1, InputLimits.MaxListTake))
            .Select(x =>
                new EvalRunListItem
                {
                    Id = x.Id,
                    ProjectId = x.ProjectId,
                    TriggeredByUserId = x.TriggeredByUserId,
                    TotalCases = x.TotalCases,
                    PassedCases = x.PassedCases,
                    ExecutionAccuracy = x.ExecutionAccuracy,
                    Status = x.Status,
                    JudgeEnabled = x.JudgeEnabled,
                    Trigger = x.Trigger,
                    CreatedTime = x.CreatedTime
                })
            .ToListAsync(cancellationToken);
    }
}

[ProjectScopeExempt("admin-gated curation (the eval harness)", Policy = ProjectScopeExemptAttribute.AdminPolicy)]
public record GetEvalRunsQuery : IRequest<List<EvalRunListItem>>
{
    public int? ProjectId { get; init; }
    public int? Take { get; init; }
}

public record EvalRunListItem
{
    public int Id { get; init; }
    public int? ProjectId { get; init; }
    public int? TriggeredByUserId { get; init; }
    public int TotalCases { get; init; }
    public int PassedCases { get; init; }
    public double ExecutionAccuracy { get; init; }
    public string Status { get; init; } = "";
    public bool JudgeEnabled { get; init; }

    /// <summary>What started the run: a person (<see cref="McpEvalRunTrigger.Manual"/>) or the nightly scheduled eval.</summary>
    public McpEvalRunTrigger Trigger { get; init; }

    public DateTime CreatedTime { get; init; }
}
