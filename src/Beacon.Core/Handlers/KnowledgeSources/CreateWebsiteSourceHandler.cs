using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class CreateWebsiteSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeSourceHostPolicy hostPolicy,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<CreateWebsiteSourceHandler> logger)
    : IRequestHandler<CreateWebsiteSourceCommand, CreateWebsiteSourceResult>
{
    public async Task<CreateWebsiteSourceResult> HandleAsync(CreateWebsiteSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Website);
        var actor = await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, null, logger, cancellationToken);
        var name = KnowledgeSourceInput.Name(request.Name);
        var address = hostPolicy.EnsureWebsiteAllowed(request.BaseUrl).AbsoluteUri;
        var mode = KnowledgeSourceInput.Mode(request.Mode);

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
            Type = KnowledgeSourceType.Website,
            Name = name,
            BaseUrl = address,
            WebsiteMode = mode,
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

        return new CreateWebsiteSourceResult(source.Id);
    }
}

/// <summary>
/// Creates a website source: the public pages of one host become documents of the project, found from the sitemap at
/// <paramref name="BaseUrl"/> or by following links from it. Nothing is requested until it is tested or synced. Needs Curate
/// in the project and the DataSourceAdmin permission (an Admin holds it); refused whoever asks while
/// <c>Beacon:KnowledgeSources:Website:Enabled</c> is off. The address passes the knowledge-source host policy, and the name
/// is unique among the project's live knowledge sources.
/// </summary>
public record CreateWebsiteSourceCommand(int ProjectId, string Name, string BaseUrl, WebsiteReadMode Mode)
    : IRequest<CreateWebsiteSourceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Curate)
    ];

    // The compiler-generated ToString prints every member; the address is printed redacted (§1.11, §1.18).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"ProjectId = {ProjectId}, Name = {Name}, BaseUrl = {RedactedPrint.Of(BaseUrl)}, Mode = {Mode}");

        return true;
    }
}

public record CreateWebsiteSourceResult(int KnowledgeSourceId);
