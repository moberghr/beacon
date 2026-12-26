using Beacon.Core.Authorization;
using Beacon.Core.ChangeApprovals;
using Warp.Core.Handlers;

namespace Beacon.Core.Handlers.Approvals;

internal sealed class ApproveChangeHandler(IChangeApprovalService changeApprovals)
    : IRequestHandler<ApproveChangeCommand, Unit>
{
    public async Task<Unit> HandleAsync(ApproveChangeCommand request, CancellationToken cancellationToken)
    {
        // The reviewer is the request's caller, never an id the request carries; the decision names people by ids that
        // are not returned to the caller.
        await changeApprovals.ApproveAsync(request.RequestId, request.Comment, request.ExpectedPayloadHash, cancellationToken);

        return Unit.Value;
    }
}

/// <summary>
/// Approves a pending change of a migration job, a data contract's Custom SQL rules, a recipient, a data source's
/// connection, the LLM connection or a grant of the Admin role, as the caller: never its requester (403; for a grant of
/// the Admin role whatever self-approval allows), a change of the LLM connection or a grant of the Admin role only by a
/// live Admin (403), for exactly the payload the reviewer was shown (<see cref="ExpectedPayloadHash"/>, required; 409
/// otherwise), while the resource still holds exactly the definition the request records (409 otherwise). A data source's
/// server is checked against its declared engine first (409, the request stays pending).
/// </summary>
[ProjectScopeExempt("gated by the Approver permission: approving a change is an approval decision, and an Approver reads every change request but the LLM-connection and Admin-grant ones, which only a live Admin reads", Policy = BeaconPermissions.ApproverPolicy)]
public record ApproveChangeCommand : IRequest<Unit>
{
    public required int RequestId { get; init; }

    public string? Comment { get; init; }

    /// <summary>The <c>PayloadHash</c> of the request's detail the reviewer was shown.</summary>
    public string? ExpectedPayloadHash { get; init; }
}
