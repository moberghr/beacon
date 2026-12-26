using Beacon.Core.Authorization;
using Beacon.Core.ChangeApprovals;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.Models.Approvals;
using Warp.Core.Handlers;

namespace Beacon.Core.Handlers.Approvals;

internal sealed class GetChangeApprovalsHandler(
    IChangeApprovalService changeApprovals,
    IProjectAccessEvaluator projectAccess,
    IBeaconPermissionAccessor permissionAccessor)
    : IRequestHandler<GetChangeApprovalsQuery, PagedList<ChangeApprovalSummary>>
{
    public async Task<PagedList<ChangeApprovalSummary>> HandleAsync(GetChangeApprovalsQuery request, CancellationToken cancellationToken)
    {
        var scope = await ChangeApprovalScopes.OfCallerAsync(projectAccess, permissionAccessor, cancellationToken);

        return await changeApprovals.GetPendingAsync(request, request.Kind, scope, cancellationToken);
    }
}

/// <summary>
/// The pending changes of migration jobs, data contracts' Custom SQL rules, recipients, data-source connections, the LLM
/// connection and grants of the Admin role, newest first unless <c>sort</c> says otherwise; of one <c>kind</c> when given.
/// An Approver (an Admin holds the permission) lists every one but the LLM connection's and the Admin role's grants,
/// which only a live Admin lists; anyone else, as for
/// query approvals, those of the migration jobs and data contracts it reads, never a recipient's or a connection's.
/// </summary>
public record GetChangeApprovalsQuery : ListRequest, IRequest<PagedList<ChangeApprovalSummary>>, IProjectFilteredRequest
{
    public ChangeApprovalKind? Kind { get; init; }
}

/// <summary>Who the caller reads change requests as (<see cref="ChangeApprovalScope"/>).</summary>
internal static class ChangeApprovalScopes
{
    public static async Task<ChangeApprovalScope> OfCallerAsync(
        IProjectAccessEvaluator projectAccess,
        IBeaconPermissionAccessor permissionAccessor,
        CancellationToken cancellationToken)
    {
        // An Approver reviews every change request (a live Admin the LLM connection's too); anyone else those of the projects
        // it reads.
        var permissions = await permissionAccessor.GetCurrentAsync(cancellationToken);
        if (permissions.Holds(BeaconPermissions.Approver))
        {
            return ChangeApprovalScope.Approver with { IsLiveAdmin = permissions.IsAdmin };
        }

        return new ChangeApprovalScope((await projectAccess.GetScopeAsync(cancellationToken)).For(ProjectAction.Read), false);
    }
}
