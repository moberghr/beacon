using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class RemoveKnowledgeSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBackgroundTaskService backgroundTasks,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<RemoveKnowledgeSourceHandler> logger)
    : IRequestHandler<RemoveKnowledgeSourceCommand, Unit>
{
    public async Task<Unit> HandleAsync(RemoveKnowledgeSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireAnyEnabled(options.Value);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // One transaction: the source's row is taken first, as a write of its documents takes it, so a sync that writes
        // later finds the source removed and writes nothing, and one that wrote first is wiped here.
        var strategy = context.Database.CreateExecutionStrategy();
        var removed = await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var taken = await KnowledgeSourceRemoval.TakeLiveAsync(context, [request.KnowledgeSourceId], null, cancellationToken);
            if (taken == 0)
            {
                throw new BeaconNotFoundException("Knowledge source not found.");
            }

            if (await backgroundTasks.IsActiveAsync(BackgroundTaskKind.KnowledgeSourceSync, request.KnowledgeSourceId, cancellationToken))
            {
                throw new BeaconConflictException(KnowledgeSourceInput.SyncActiveMessage);
            }

            if (await backgroundTasks.IsActiveAsync(BackgroundTaskKind.DocumentUpload, request.KnowledgeSourceId, cancellationToken))
            {
                throw new BeaconConflictException(KnowledgeSourceInput.UploadActiveMessage);
            }

            var source = await context.ProjectKnowledgeSources
                .Where(x => x.Id == request.KnowledgeSourceId)
                .Where(x => x.ArchivedTime == null)
                .FirstOrDefaultAsync(cancellationToken);
            if (source == null)
            {
                throw new BeaconNotFoundException("Knowledge source not found.");
            }

            KnowledgeSourceInput.RequireEnabled(options.Value, source.Type);

            source.Archive();
            if (source.EncryptedCredentials != null)
            {
                source.EncryptedCredentials = KnowledgeSourceRemoval.RemovedCredentials;
            }

            var archivedTime = source.ArchivedTime!.Value;

            // Every document of the source, archived ones included: their text goes and their chunks and vectors with it.
            var documentIds = await context.ProjectImportedDocuments
                .IgnoreQueryFilters()
                .Where(x => x.KnowledgeSourceId == source.Id)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
            await WipeDocumentsAsync(context, source, documentIds, archivedTime, cancellationToken);

            // The keys that could write to it have nothing left to write to.
            var apiKeyIds = await context.ProjectKnowledgeSourceApiKeys
                .Where(x => x.KnowledgeSourceId == source.Id)
                .OrderBy(x => x.ApiKeyId)
                .Select(x => x.ApiKeyId)
                .ToListAsync(cancellationToken);
            await context.ProjectKnowledgeSourceApiKeys
                .Where(x => x.KnowledgeSourceId == source.Id)
                .ExecuteDeleteAsync(cancellationToken);

            // A file whose upload never ran.
            await context.ProjectDocumentUploads
                .Where(x => x.KnowledgeSourceId == source.Id)
                .ExecuteDeleteAsync(cancellationToken);

            var details = new SecurityAuditDetails()
                .Add("knowledgeSourceId", source.Id)
                .Add("projectId", source.ProjectId)
                .Add("documents", documentIds.Count);
            if (apiKeyIds.Count > 0)
            {
                details.Add("apiKeysRemoved", apiKeyIds);
            }

            await securityAudit.StageAsync(
                context,
                new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceRemoved)
                    .On(SecurityAuditResources.KnowledgeSource, source.Id)
                    .InProject(source.ProjectId)
                    .With(details),
                cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new
            {
                source.ProjectId,
                Documents = documentIds.Count
            };
        });

        logger.LogInformation(
            "Knowledge source {KnowledgeSourceId} of project {ProjectId} was removed with {DocumentCount} documents.",
            request.KnowledgeSourceId,
            removed.ProjectId,
            removed.Documents);

        return Unit.Value;
    }

    private static async Task WipeDocumentsAsync(
        BeaconContext context,
        ProjectKnowledgeSource source,
        List<int> documentIds,
        DateTime archivedTime,
        CancellationToken cancellationToken)
    {
        if (documentIds.Count == 0)
        {
            return;
        }

        var chunkIds = await ImportedDocumentChunks.Of(context, source.ProjectId, documentIds)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        if (chunkIds.Count > 0)
        {
            await ImportedDocumentChunks.EmbeddingsOf(context, source.ProjectId, chunkIds)
                .ExecuteDeleteAsync(cancellationToken);
            await ImportedDocumentChunks.Of(context, source.ProjectId, documentIds)
                .ExecuteDeleteAsync(cancellationToken);
        }

        await context.ProjectImportedDocuments
            .IgnoreQueryFilters()
            .Where(x => x.KnowledgeSourceId == source.Id)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.ArchivedTime, y => y.ArchivedTime ?? archivedTime)
                    .SetProperty(y => y.Title, KnowledgeSourceRemoval.RemovedTitle)
                    .SetProperty(y => y.Content, string.Empty)
                    .SetProperty(y => y.ContentHash, string.Empty)
                    .SetProperty(y => y.FrontmatterJson, (string?)null)
                    .SetProperty(y => y.ContentBytes, (int?)null)
                    .SetProperty(y => y.SourceUrl, (string?)null),
                cancellationToken);

        // A Confluence path is a page id; any other path is text its writer chose, so it goes too. The id keeps it unique.
        if (source.Type != KnowledgeSourceType.Confluence)
        {
            await context.ProjectImportedDocuments
                .IgnoreQueryFilters()
                .Where(x => x.KnowledgeSourceId == source.Id)
                .ExecuteUpdateAsync(
                    x => x
                        .SetProperty(y => y.Path, y => KnowledgeSourceRemoval.RemovedPathPrefix + y.Id)
                        .SetProperty(y => y.CanonicalPath, y => KnowledgeSourceRemoval.CanonicalRemovedPathPrefix + y.Id),
                    cancellationToken);
        }
    }
}

/// <summary>
/// Removes a knowledge source: it is archived, its stored credentials replaced and its list of allowed API keys deleted, and every document it imported (archived
/// ones included) is archived with its title, content, front matter and link (and every path but a Confluence page id) wiped and its chunks and vectors deleted, a file waiting to be read deleted, in
/// one transaction with the <c>knowledge_sources.source_removed</c> event. Refused (409) while a sync of it or an upload to it is queued or
/// running; a sync that ends after the removal writes nothing. Same access as changing one: Curate in its project and the
/// DataSourceAdmin permission, and refused while the deployment lock of the source's type is off. A removed source is not
/// found again (404); its name can be used by a new source.
/// </summary>
public record RemoveKnowledgeSourceCommand(int KnowledgeSourceId) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];
}
