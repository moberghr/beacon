using Warp.Core.Handlers;
using Beacon.AI.Services.Ai.AiActor;
using Beacon.AI.Services.Ai.AiActor.Models;
using Beacon.Core.Handlers.AiActors;

namespace Beacon.AI.Handlers.AiActors;

internal sealed class GetPendingPlansHandler(AiActorService aiActorService)
    : IRequestHandler<GetPendingPlansQuery, GetPendingPlansResult>
{
    public async Task<GetPendingPlansResult> HandleAsync(
        GetPendingPlansQuery request,
        CancellationToken cancellationToken)
    {
        var plans = await aiActorService.GetPendingPlansAsync(request.ActorId, cancellationToken);

        return new GetPendingPlansResult
        {
            Plans = plans
        };
    }
}

