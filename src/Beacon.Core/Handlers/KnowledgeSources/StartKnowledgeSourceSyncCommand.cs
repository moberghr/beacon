using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class StartKnowledgeSourceSyncHandler(
    IBackgroundTaskService backgroundTasks,
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    BackgroundTaskRequesterPermissions permissions,
    IOptions<KnowledgeSourceOptions> options,
    ILogger<StartKnowledgeSourceSyncHandler> logger)
    : IRequestHandler<StartKnowledgeSourceSyncCommand, BackgroundTaskTicket>
{
    internal const string AlreadyRunningMessage = "A sync of this knowledge source is already running; try again when it has finished.";

    public async Task<BackgroundTaskTicket> HandleAsync(StartKnowledgeSourceSyncCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireAnyEnabled(options.Value);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);

        // An Admin's project check is decided without reading the source, so its existence is checked here.
        var projectId = await LiveSourceProjectAsync(request.KnowledgeSourceId, cancellationToken);

        // The task records where the caller's DataSourceAdmin permission came from: the job re-checks a stored role live,
        // and relies on one the identity provider granted at this sign-in only shortly after the start.
        var grant = await permissions.GrantAtStartAsync(BeaconPermissions.DataSourceAdmin, cancellationToken);

        // One sync per source is queued or running at a time. The request is on record with the task, ids only, in the same
        // save that records the task (before the job runner has it); the sync's own result is recorded when it ends.
        return await backgroundTasks.StartAsync(
                BackgroundTaskKind.KnowledgeSourceSync,
                request.KnowledgeSourceId,
                taskId => new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceSyncRequested)
                    .On(SecurityAuditResources.KnowledgeSource, request.KnowledgeSourceId)
                    .InProject(projectId)
                    .With(new SecurityAuditDetails()
                        .Add("taskId", taskId)
                        .AddCode("permissionSource", grant?.Source)),
                grant,
                cancellationToken)
            ?? throw new BeaconRateLimitedException(AlreadyRunningMessage);
    }

    // The project of a live (not archived), enabled source: 404 when there is none, 400 when it is disabled.
    private async Task<int> LiveSourceProjectAsync(int knowledgeSourceId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var source = await context.ProjectKnowledgeSources
            .Where(x => x.Id == knowledgeSourceId)
            .Select(x =>
                new
                {
                    x.ProjectId,
                    x.Type,
                    x.DisabledTime
                })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BeaconNotFoundException("Knowledge source not found.");
        KnowledgeSourceInput.RequireSynced(source.Type);
        KnowledgeSourceInput.RequireEnabled(options.Value, source.Type);
        if (source.DisabledTime != null)
        {
            throw new InvalidOperationException(KnowledgeSourceInput.DisabledSourceMessage);
        }

        return source.ProjectId;
    }
}

/// <summary>
/// Starts a sync of a Confluence or website source as a background task and answers at once with its ticket; its state is read with
/// <see cref="GetKnowledgeSourceSyncQuery"/>, and the user who started it gets <c>JobStatusChanged</c> for its job. A source
/// with a sync queued or running refuses a second one (429); a disabled source is not synced (400). Needs Curate in the
/// source's project and the DataSourceAdmin permission, and is refused while the lock of the source's type
/// (<c>Beacon:KnowledgeSources:Enabled</c>, <c>:Website:Enabled</c>) is off.
/// The task runs as the caller and is skipped when, by then, the caller may no longer manage the project or no longer holds
/// DataSourceAdmin.
/// </summary>
public record StartKnowledgeSourceSyncCommand(int KnowledgeSourceId) : IRequest<BackgroundTaskTicket>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];
}
