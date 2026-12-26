using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class CreateUploadSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<CreateUploadSourceHandler> logger)
    : IRequestHandler<CreateUploadSourceCommand, CreateUploadSourceResult>
{
    public async Task<CreateUploadSourceResult> HandleAsync(CreateUploadSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Upload);
        var actor = await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, null, logger, cancellationToken);
        var name = KnowledgeSourceInput.Name(request.Name);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // An Admin's project check is decided without reading the project, so its existence is checked here.
        var projectExists = await context.Projects
            .Where(x => x.Id == request.ProjectId)
            .AnyAsync(cancellationToken);
        if (!projectExists)
        {
            throw new BeaconNotFoundException("Project not found.");
        }

        await KnowledgeSourceInput.RequireUniqueNameAsync(context, request.ProjectId, name, null, cancellationToken);

        var source = new ProjectKnowledgeSource
        {
            ProjectId = request.ProjectId,
            Type = KnowledgeSourceType.Upload,
            Name = name,
            CreatedByUserId = actor.UserId
        };

        context.ProjectKnowledgeSources.Add(source);
        try
        {
            await securityAudit.SaveWithEventsAsync(
                context,
                () =>
                [
                    new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceCreated)
                        .On(SecurityAuditResources.KnowledgeSource, source.Id)
                        .InProject(source.ProjectId)
                ],
                cancellationToken);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // A concurrent save took the name between the check above and this write (the index is the arbiter).
            throw new InvalidOperationException(KnowledgeSourceInput.NameTakenMessage, ex);
        }

        return new CreateUploadSourceResult(source.Id);
    }
}

/// <summary>
/// Creates an upload source: a place in the project a DataSourceAdmin uploads Markdown and Word files to. A project may
/// have several, each with its own audience. Needs Curate in the project and the DataSourceAdmin permission (an Admin holds
/// it); refused whoever asks while <c>Beacon:KnowledgeSources:Upload:Enabled</c> is off. The name is unique among the
/// project's live knowledge sources.
/// </summary>
public record CreateUploadSourceCommand(int ProjectId, string Name) : IRequest<CreateUploadSourceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Curate)
    ];
}

public record CreateUploadSourceResult(int KnowledgeSourceId);
