using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.AI.Services.Ai.AiActor;
using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Handlers.AiActors;

namespace Beacon.AI.Handlers.AiActors;

internal sealed class PauseAiActorHandler : IRequestHandler<PauseAiActorCommand, PauseAiActorResult>
{
    private readonly AiActorService _aiActorService;
    private readonly ILogger<PauseAiActorHandler> _logger;
    private readonly IBeaconActorAccessor _actorAccessor;
    private readonly IDbContextFactory<BeaconContext> _contextFactory;

    public PauseAiActorHandler(
        AiActorService aiActorService,
        ILogger<PauseAiActorHandler> logger,
        IBeaconActorAccessor actorAccessor,
        IDbContextFactory<BeaconContext> contextFactory)
    {
        _aiActorService = aiActorService;
        _logger = logger;
        _actorAccessor = actorAccessor;
        _contextFactory = contextFactory;
    }

    public async Task<PauseAiActorResult> HandleAsync(
        PauseAiActorCommand request,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Pausing AI Actor {ActorId}", request.ActorId);

        await AiActorOwnership.EnsureCreatorOrAdminAsync(_actorAccessor, _contextFactory, request.ActorId, _logger, cancellationToken);

        await _aiActorService.PauseActorAsync(request.ActorId, cancellationToken);

        return new PauseAiActorResult
        {
            Success = true,
            ActorId = request.ActorId
        };
    }
}

