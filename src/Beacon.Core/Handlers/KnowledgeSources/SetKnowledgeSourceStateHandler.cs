using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class SetKnowledgeSourceStateHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    ILogger<SetKnowledgeSourceStateHandler> logger)
    : IRequestHandler<SetKnowledgeSourceStateCommand, SetKnowledgeSourceStateResult>
{
    public async Task<SetKnowledgeSourceStateResult> HandleAsync(SetKnowledgeSourceStateCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireAnyEnabled(options.Value);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var source = await context.ProjectKnowledgeSources
            .Where(x => x.Id == request.KnowledgeSourceId)
            .FirstOrDefaultAsync(cancellationToken);
        if (source == null)
        {
            throw new BeaconNotFoundException("Knowledge source not found.");
        }

        KnowledgeSourceInput.RequireEnabled(options.Value, source.Type);

        // Already in the asked state: nothing to save or record.
        if ((source.DisabledTime == null) == request.Enabled)
        {
            return new SetKnowledgeSourceStateResult(source.Id, source.DisabledTime);
        }

        source.DisabledTime = request.Enabled ? null : timeProvider.GetUtcNow().UtcDateTime;

        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(request.Enabled ? SecurityAuditActions.KnowledgeSourceEnabled : SecurityAuditActions.KnowledgeSourceDisabled)
                .On(SecurityAuditResources.KnowledgeSource, source.Id)
                .InProject(source.ProjectId),
            cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        return new SetKnowledgeSourceStateResult(source.Id, source.DisabledTime);
    }
}

/// <summary>
/// Disables or enables a knowledge source. A disabled source keeps its documents, and a sync of it ends without reading
/// the site (<c>KnowledgeSourceSyncCodes.Disabled</c>); a push to it is refused. Same access as changing one: Curate in its project and the DataSourceAdmin
/// permission, and refused while the deployment lock of the source's type is off. A request for the state the source is
/// already in changes and records nothing.
/// </summary>
public record SetKnowledgeSourceStateCommand(int KnowledgeSourceId, bool Enabled)
    : IRequest<SetKnowledgeSourceStateResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];
}

public record SetKnowledgeSourceStateResult(int KnowledgeSourceId, DateTime? DisabledTime);
