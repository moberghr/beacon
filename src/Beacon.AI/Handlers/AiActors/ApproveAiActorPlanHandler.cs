using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.AI.Services.Ai.AiActor;
using Beacon.AI.Services.Ai.AiActor.Models;
using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Handlers.AiActors;

namespace Beacon.AI.Handlers.AiActors;

internal sealed class ApproveAiActorPlanHandler(
    AiActorService aiActorService,
    ILogger<ApproveAiActorPlanHandler> logger,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IDbContextFactory<BeaconContext> contextFactory,
    BeaconConfiguration configuration)
    : IRequestHandler<ApproveAiActorPlanCommand, ApproveAiActorPlanResult>
{
    public async Task<ApproveAiActorPlanResult> HandleAsync(
        ApproveAiActorPlanCommand request,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Approving plan {PlanId} by user {UserId}",
            request.PlanId, request.UserId);

        // Approving runs the plan's actions against queries and subscriptions: the actor's creator's or an Admin's, and with
        // the approval workflow on an Approver's other than the creator.
        await AiActorOwnership.EnsureMayApprovePlanAsync(actorAccessor, permissionAccessor, contextFactory, configuration, request.PlanId, logger, cancellationToken);

        // The reviewer the plan records is the caller as Beacon names them (Users.ExternalId), never an id the request
        // carries: the query changes the approval submits compare it with their own approvers.
        var reviewer = await actorAccessor.GetCurrentAsync(cancellationToken);
        var options = new ApprovePlanOptions
        {
            PlanId = request.PlanId,
            UserId = reviewer.UserId,
            Comment = request.Comment
        };

        var result = await aiActorService.ApprovePlanAsync(options, cancellationToken);

        return new ApproveAiActorPlanResult
        {
            Success = result.Success,
            ExecutionId = result.ExecutionId,
            DecisionSummary = result.DecisionSummary,
            QueriesCreated = result.QueriesCreated,
            QueriesRefined = result.QueriesRefined,
            SubscriptionsCreated = result.SubscriptionsCreated,
            TokensUsed = result.TokensUsed,
            EstimatedCost = result.EstimatedCost,
            Duration = result.Duration,
            ErrorMessage = result.ErrorMessage
        };
    }
}

