using Beacon.Core.Services;
using Warp.Core.Handlers;
using Beacon.Core.Authorization;

namespace Beacon.Core.Handlers.Subscriptions;

internal sealed class DeleteSubscriptionHandler(ISubscriptionService subscriptionService)
    : IRequestHandler<DeleteSubscriptionCommand, Unit>
{
    public async Task<Unit> HandleAsync(DeleteSubscriptionCommand request, CancellationToken cancellationToken)
    {
        await subscriptionService.DeleteSubscription(request.SubscriptionId, cancellationToken);

        return Unit.Value;
    }
}

public record DeleteSubscriptionCommand(int SubscriptionId) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Subscription(SubscriptionId), ProjectAction.Manage)
    ];
}
