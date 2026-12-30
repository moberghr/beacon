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

internal sealed class CreatePushSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    ILogger<CreatePushSourceHandler> logger)
    : IRequestHandler<CreatePushSourceCommand, CreatePushSourceResult>
{
    private const string TakenMessage = "Another knowledge source of this project already has this name or key.";

    public async Task<CreatePushSourceResult> HandleAsync(CreatePushSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Push);
        var actor = await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, null, logger, cancellationToken);

        var name = KnowledgeSourceInput.Name(request.Name);
        var key = PushSourceInput.Key(request.Key);
        var apiKeyIds = PushSourceInput.ApiKeyIds(request.ApiKeyIds);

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

        var keyTaken = await context.ProjectKnowledgeSources
            .Where(x => x.ProjectId == request.ProjectId)
            .Where(x => x.PushKey == key)
            .AnyAsync(cancellationToken);
        if (keyTaken)
        {
            throw new InvalidOperationException(PushSourceInput.KeyTakenMessage);
        }

        await PushSourceInput.RequireUsableKeysAsync(context, request.ProjectId, apiKeyIds, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

        var source = new ProjectKnowledgeSource
        {
            ProjectId = request.ProjectId,
            Type = KnowledgeSourceType.Push,
            Name = name,
            PushKey = key,
            CreatedByUserId = actor.UserId,
            ApiKeys = apiKeyIds
                .Select(x => new ProjectKnowledgeSourceApiKey { ApiKeyId = x })
                .ToList()
        };

        context.ProjectKnowledgeSources.Add(source);
        try
        {
            await securityAudit.SaveWithEventsAsync(
                context,
                () =>
                [
                    new SecurityAuditEntry(SecurityAuditActions.PushSourceCreated)
                        .On(SecurityAuditResources.KnowledgeSource, source.Id)
                        .InProject(source.ProjectId)
                        .With(new SecurityAuditDetails()
                            .Add("apiKeysAdded", apiKeyIds))
                ],
                cancellationToken);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // A concurrent save took the name or key between the checks above and this write (the indexes are the arbiter).
            throw new InvalidOperationException(TakenMessage, ex);
        }

        return new CreatePushSourceResult(source.Id);
    }
}

/// <summary>
/// Creates a push source: a place in the project an external system writes documents to, under <paramref name="Key"/> in
/// the push API's routes, with one of the API keys <paramref name="ApiKeyIds"/> names. A key not named here is refused,
/// whatever its scope or project rights; none may be named yet, and then nothing can write. Needs Curate in the project
/// and the DataSourceAdmin permission (an Admin holds it); refused whoever asks while
/// <c>Beacon:KnowledgeSources:Push:Enabled</c> is off. The name is unique among the project's live knowledge sources, the
/// key among its live push sources; the key never changes.
/// </summary>
public record CreatePushSourceCommand(
    int ProjectId,
    string Name,
    string Key,
    [property: ProjectScopeExempt("API keys, not project resources: the handler accepts only keys limited to ProjectId")] List<int>? ApiKeyIds)
    : IRequest<CreatePushSourceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Curate)
    ];
}

public record CreatePushSourceResult(int KnowledgeSourceId);
