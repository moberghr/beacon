using Beacon.Core.Services;
using Warp.Core.Handlers;
using Beacon.Core.Authorization;

namespace Beacon.Core.Handlers.Subscriptions;

internal sealed class RemoveSubscriptionRecipientHandler(ISubscriptionService subscriptionService)
    : IRequestHandler<RemoveSubscriptionRecipientCommand, Unit>
{
    public async Task<Unit> HandleAsync(RemoveSubscriptionRecipientCommand request, CancellationToken cancellationToken)
    {
        await subscriptionService.RemoveRecipient(request.SubscriptionId, request.RecipientId, cancellationToken);

        return Unit.Value;
    }
}

public record RemoveSubscriptionRecipientCommand(
    int SubscriptionId,
    [property: ProjectScopeExempt("recipients are project-less; detaching one needs Write on the subscription, checked")] int RecipientId) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Subscription(SubscriptionId), ProjectAction.Write)
    ];
}
