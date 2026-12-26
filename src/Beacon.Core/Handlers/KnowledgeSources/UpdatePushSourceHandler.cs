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

internal sealed class UpdatePushSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    ILogger<UpdatePushSourceHandler> logger)
    : IRequestHandler<UpdatePushSourceCommand, UpdatePushSourceResult>
{
    public async Task<UpdatePushSourceResult> HandleAsync(UpdatePushSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Push);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);

        var name = KnowledgeSourceInput.Name(request.Name);
        // A request without the list may only mean to change the name; it never takes every key off the source.
        var apiKeyIds = PushSourceInput.ApiKeyIds(request.ApiKeyIds ?? throw new BeaconValidationException(PushSourceInput.ApiKeysMissingMessage));

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // The source's row is taken first, as a push takes it: a push that comes after this commit sees the new key list, and
        // two edits never add the same key twice.
        var strategy = context.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(async () =>
            {
                context.ChangeTracker.Clear();
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

                if (await KnowledgeSourceRemoval.TakeLiveAsync(context, [request.KnowledgeSourceId], null, cancellationToken) == 0)
                {
                    throw new BeaconNotFoundException(PushSourceAccess.SourceNotFoundMessage);
                }

                var changed = await ApplyAsync(context, request.KnowledgeSourceId, name, apiKeyIds, cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new UpdatePushSourceResult(request.KnowledgeSourceId, changed);
            });
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // A concurrent save took the name between the check and this write (the index is the arbiter).
            throw new InvalidOperationException(KnowledgeSourceInput.NameTakenMessage, ex);
        }
    }

    // Whether anything changed; nothing is saved or recorded otherwise.
    private async Task<bool> ApplyAsync(BeaconContext context, int knowledgeSourceId, string name, List<int> apiKeyIds, CancellationToken cancellationToken)
    {
        var source = await context.ProjectKnowledgeSources
            .Where(x => x.Id == knowledgeSourceId)
            .Where(x => x.Type == KnowledgeSourceType.Push)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BeaconNotFoundException(PushSourceAccess.SourceNotFoundMessage);
        var stored = await context.ProjectKnowledgeSourceApiKeys
            .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
            .ToListAsync(cancellationToken);

        var added = apiKeyIds
            .Except(stored.Select(x => x.ApiKeyId))
            .ToList();
        var removed = stored
            .Where(x => !apiKeyIds.Contains(x.ApiKeyId))
            .ToList();
        var nameChanged = source.Name != name;
        if (!nameChanged && added.Count == 0 && removed.Count == 0)
        {
            return false;
        }

        if (nameChanged)
        {
            await KnowledgeSourceInput.RequireUniqueNameAsync(context, source.ProjectId, name, source.Id, cancellationToken);
        }

        // Only the added keys: one listed earlier and revoked since does not stand in the way of another change.
        await PushSourceInput.RequireUsableKeysAsync(context, source.ProjectId, added, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

        source.Name = name;
        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.PushSourceUpdated)
                .On(SecurityAuditResources.KnowledgeSource, source.Id)
                .InProject(source.ProjectId)
                .With(new SecurityAuditDetails()
                    .Add("nameChanged", nameChanged)
                    .Add("apiKeysAdded", added)
                    .Add("apiKeysRemoved", removed.Select(x => x.ApiKeyId))),
            cancellationToken);
        context.ProjectKnowledgeSourceApiKeys.RemoveRange(removed);
        context.ProjectKnowledgeSourceApiKeys.AddRange(added
            .Select(x =>
                new ProjectKnowledgeSourceApiKey
                {
                    KnowledgeSourceId = source.Id,
                    ApiKeyId = x
                }));
        await context.SaveChangesAsync(cancellationToken);

        return true;
    }
}

/// <summary>
/// Changes a push source's name and the API keys that may write to it: <paramref name="ApiKeyIds"/> is the whole list, and
/// a key left out is refused from its next push on, an empty list takes them all off, and a missing one is refused (400). Same access as creating one: Curate in its project and the
/// DataSourceAdmin permission, and refused while <c>Beacon:KnowledgeSources:Push:Enabled</c> is off. The source's own key
/// never changes. <c>Changed</c> is false when the request changed nothing (nothing saved or recorded).
/// </summary>
public record UpdatePushSourceCommand(
    int KnowledgeSourceId,
    string Name,
    [property: ProjectScopeExempt("API keys, not project resources: the handler accepts only keys limited to the source's project")] List<int>? ApiKeyIds)
    : IRequest<UpdatePushSourceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];
}

public record UpdatePushSourceResult(int KnowledgeSourceId, bool Changed);
