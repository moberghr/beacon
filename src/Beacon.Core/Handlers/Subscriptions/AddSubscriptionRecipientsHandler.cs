using Beacon.Core.Services;
using Warp.Core.Handlers;
using Beacon.Core.Authorization;

namespace Beacon.Core.Handlers.Subscriptions;

internal sealed class AddSubscriptionRecipientsHandler(ISubscriptionService subscriptionService)
    : IRequestHandler<AddSubscriptionRecipientsCommand, Unit>
{
    public async Task<Unit> HandleAsync(AddSubscriptionRecipientsCommand request, CancellationToken cancellationToken)
    {
        if (request.RecipientIds is null || request.RecipientIds.Count == 0)
        {
            throw new InvalidOperationException("At least one recipient id is required.");
        }

        await subscriptionService.AddRecipients(request.SubscriptionId, request.RecipientIds, cancellationToken);

        return Unit.Value;
    }
}

public record AddSubscriptionRecipientsCommand(
    int SubscriptionId,
    [property: ProjectScopeExempt("recipients are project-less; attaching them needs Write on the subscription, checked")] List<int> RecipientIds) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Subscription(SubscriptionId), ProjectAction.Write)
    ];
}
