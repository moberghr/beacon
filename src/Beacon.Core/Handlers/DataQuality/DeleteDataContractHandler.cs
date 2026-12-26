using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Core.Worker;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.DataQuality.DeleteDataContract;

internal sealed class DeleteDataContractHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconScheduler scheduler,
    IBeaconUserContext userContext,
    IBeaconActorAccessor actorAccessor,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    ILogger<DeleteDataContractHandler> logger) : IRequestHandler<DeleteDataContractCommand, Unit>
{
    public async Task<Unit> HandleAsync(DeleteDataContractCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var contract = await context.DataContracts
            .Where(c => c.Id == request.DataContractId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw DataContractOwnership.Missing(actor, request.DataContractId, logger);

        DataContractOwnership.EnsureOwnerOrAdmin(actor, contract.Id, contract.OwnerUserId, logger);

        // A contract that carries a CustomSql rule is an Admin's to create, change and delete.
        var hasCustomSql = await context.DataContractRules
            .Where(x => x.DataContractId == contract.Id)
            .Where(x => x.RuleType == DataContractRuleType.CustomSql)
            .AnyAsync(cancellationToken);
        if (hasCustomSql)
        {
            DataQualityRuleGuard.EnsureAdmin(userContext);
        }

        contract.Archive();
        contract.RecordChangeBy(actor, timeProvider);
        await securityAudit.StageAsync(context, DataContractAuditEntries.Archived(contract.Id), cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        // The archive is committed before the job is removed: Beacon's store and the scheduler's share no transaction. If the
        // removal then fails, the job of an archived contract finds nothing to evaluate; the reverse order could unschedule a
        // contract whose archive was never saved.
        await scheduler.RemoveDataQualityJob(contract.Id, contract.Name);

        return Unit.Value;
    }
}

public record DeleteDataContractCommand(int DataContractId) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.DataContract(DataContractId), ProjectAction.Manage)
    ];
}
