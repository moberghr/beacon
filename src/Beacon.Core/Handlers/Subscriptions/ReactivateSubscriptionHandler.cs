using Beacon.Core.Services;
using MediatR;
using Beacon.Core.Authorization;

namespace Beacon.Core.Handlers.Subscriptions;

internal sealed class ReactivateSubscriptionHandler(ISubscriptionService subscriptionService)
    : IRequestHandler<ReactivateSubscriptionCommand, Unit>
{
    public async Task<Unit> Handle(ReactivateSubscriptionCommand request, CancellationToken cancellationToken)
    {
        await subscriptionService.ReactivateSubscription(request.SubscriptionId, cancellationToken);

        return Unit.Value;
    }
}

public record ReactivateSubscriptionCommand(int SubscriptionId) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Subscription(SubscriptionId), ProjectAction.Write)
    ];
}
