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
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class CreateKnowledgeSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeSourceHostPolicy hostPolicy,
    IEncryptionService encryptionService,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<CreateKnowledgeSourceHandler> logger)
    : IRequestHandler<CreateKnowledgeSourceCommand, CreateKnowledgeSourceResult>
{
    public async Task<CreateKnowledgeSourceResult> HandleAsync(CreateKnowledgeSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value);
        var actor = await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, null, logger, cancellationToken);

        var name = KnowledgeSourceInput.Name(request.Name);
        var site = KnowledgeSourceInput.Site(hostPolicy, request.BaseUrl);
        var scope = KnowledgeSourceInput.Scope(request.SpaceKeys, request.LabelFilter, request.RootPageId);
        var credentials = KnowledgeSourceInput.Credentials(request.Email, request.ApiToken);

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
            Type = KnowledgeSourceType.Confluence,
            Name = name,
            BaseUrl = site,
            SpaceKeys = scope.SpaceKeys,
            LabelFilter = scope.LabelFilter,
            RootPageId = scope.RootPageId,
            EncryptedCredentials = encryptionService.Encrypt(KnowledgeSourceCredentialsJson.Write(credentials)),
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
                        .With(new SecurityAuditDetails()
                            .Add("type", source.Type)
                            .Add("spaceKeyCount", scope.SpaceKeyCount)
                            .Add("labelCount", scope.LabelCount)
                            .Add("rootPageSet", scope.RootPageId != null))
                ],
                cancellationToken);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // A concurrent save took the name between the check above and this write (the index is the arbiter).
            throw new InvalidOperationException(KnowledgeSourceInput.NameTakenMessage, ex);
        }

        return new CreateKnowledgeSourceResult(source.Id);
    }
}

/// <summary>
/// Connects a Confluence Cloud site to a project: the pages of <paramref name="SpaceKeys"/> (with any of
/// <paramref name="LabelFilter"/> when given, and only <paramref name="RootPageId"/> and the pages below it when given) are
/// imported by its syncs. The site URL must pass the knowledge-source host policy (https, and a host listed in
/// <c>Beacon:KnowledgeSources:AllowedHosts</c> when that list is set); the account e-mail and API token are stored encrypted
/// and never returned. Needs Curate in the project and the DataSourceAdmin permission (an Admin holds it); refused whoever
/// asks while <c>Beacon:KnowledgeSources:Enabled</c> is off. The name is unique among the project's live sources. Scheduled
/// syncs run as the creator.
/// </summary>
public record CreateKnowledgeSourceCommand(
    int ProjectId,
    string Name,
    string BaseUrl,
    List<string> SpaceKeys,
    List<string>? LabelFilter,
    [property: ProjectScopeExempt("a page id on the external Confluence site, not a Beacon resource")] string? RootPageId,
    string Email,
    string ApiToken) : IRequest<CreateKnowledgeSourceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Curate)
    ];

    // The compiler-generated ToString prints every member; the site URL (§1.11, §1.18), the account e-mail and the token are printed redacted.
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"ProjectId = {ProjectId}, Name = {Name}, BaseUrl = {RedactedPrint.Of(BaseUrl)}, SpaceKeys = {SpaceKeys}, LabelFilter = {LabelFilter}, RootPageId = {RootPageId}, Email = {RedactedPrint.Of(Email)}, ApiToken = {RedactedPrint.Of(ApiToken)}");

        return true;
    }
}

public record CreateKnowledgeSourceResult(int KnowledgeSourceId);
