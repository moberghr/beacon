using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.AI.Services.GitHub;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Handlers.Projects;
using Beacon.Core.SecurityAudit;

namespace Beacon.AI.Handlers.Projects;

internal sealed class ScanAllRepositoriesHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IGitHubScannerService scanner,
    IBeaconActorAccessor actorAccessor,
    ISecurityAuditRecorder securityAudit,
    ILogger<ScanAllRepositoriesHandler> logger)
    : IRequestHandler<ScanAllRepositoriesCommand, ScanAllRepositoriesResult>
{
    public async Task<ScanAllRepositoriesResult> HandleAsync(
        ScanAllRepositoriesCommand request,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var repoIds = await RepositoryScans.RepositoryIdsAsync(context, request.ProjectId, cancellationToken);

        // A scan reads the project's code with its stored credentials: logged as a security event, ids only.
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        logger.LogInformation(
            ProjectAccessEvents.RepositoryScanRequested,
            "Repository scan requested: project {ProjectId}, repositories {RepositoryIds}, by user {ActorId}",
            request.ProjectId,
            repoIds,
            actor.LogId);
        await securityAudit.RecordAsync(
            new SecurityAuditEntry(SecurityAuditActions.RepositoryScanRequested)
                .On(SecurityAuditResources.Project, request.ProjectId)
                .InProject(request.ProjectId)
                .With(new SecurityAuditDetails().Add("repositoryIds", repoIds)),
            cancellationToken);

        return await RepositoryScans.ScanAsync(context, scanner, logger, request.ProjectId, repoIds, cancellationToken);
    }
}
