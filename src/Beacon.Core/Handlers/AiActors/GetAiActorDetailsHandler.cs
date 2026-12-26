using Warp.Core.Handlers;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models.Ai;
using Beacon.Core.Data.Entities;
using Beacon.Core.Authorization;



namespace Beacon.Core.Handlers.AiActors;

public record GetAiActorDetailsQuery : IRequest<GetAiActorDetailsResult?>, IProjectAuthorizedRequest
{
    public required int ActorId { get; init; }
    public int? ExecutionHistoryLimit { get; init; } = 10;

    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.AiActor(ActorId), ProjectAction.Read)
    ];
}

public record GetAiActorDetailsResult
{
    public int ActorId { get; init; }
    public string Name { get; init; } = null!;
    public string Instructions { get; init; } = null!;
    public string? AdditionalContext { get; init; }
    public int DataSourceId { get; init; }
    public string DataSourceName { get; init; } = null!;
    public AiActorStatus Status { get; init; }
    public int MaxQueries { get; init; }
    public int MaxSubscriptionsPerQuery { get; init; }
    public bool RequiresApproval { get; init; }

    /// <summary>A creator is recorded: the actor's background think cycles run as the creator, checked at every cycle.</summary>
    public bool HasOwner { get; init; }

    /// <summary>
    /// The creator's display name, or a neutral "User {id}" label without one (never the user name or external id); null
    /// when there is no creator or no matching user.
    /// </summary>
    public string? OwnerDisplayName { get; init; }

    public int TotalTokensUsed { get; init; }
    public decimal TotalCost { get; init; }
    public DateTime? LastThinkTime { get; init; }
    public int ThinkCount { get; init; }
    public string? LastError { get; init; }
    public DateTime CreatedTime { get; init; }
    public DateTime? ArchivedTime { get; init; }
    public int PendingPlanCount { get; init; }
    public List<AiActorQueryInfo> Queries { get; init; } = new();
    public List<AiActorSubscriptionInfo> Subscriptions { get; init; } = new();
    public List<AiActorExecutionInfo> RecentExecutions { get; init; } = new();
}

public record AiActorQueryInfo
{
    public int QueryId { get; init; }
    public string Name { get; init; } = null!;
    public string? Description { get; init; }
    public int SubscriptionCount { get; init; }
    public bool IsLocked { get; init; }
    public DateTime? LockedAt { get; init; }
    public DateTime CreatedTime { get; init; }
}

public record AiActorSubscriptionInfo
{
    public int SubscriptionId { get; init; }
    public int QueryId { get; init; }
    public string QueryName { get; init; } = null!;
    public string CronExpression { get; init; } = null!;
    public NotificationTrigger NotificationTrigger { get; init; }
    public DateTime CreatedTime { get; init; }
}

public record AiActorExecutionInfo
{
    public int ExecutionId { get; init; }
    public AiActorExecutionPhase Phase { get; init; }
    public DateTime StartedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public int QueriesCreated { get; init; }
    public int SubscriptionsCreated { get; init; }
    public int TokensUsed { get; init; }
    public decimal EstimatedCost { get; init; }
    public string? DecisionSummary { get; init; }
    public string? ErrorMessage { get; init; }
}
