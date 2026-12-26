using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class DeleteUploadedDocumentHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeDocumentWriter writer,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<DeleteUploadedDocumentHandler> logger)
    : IRequestHandler<DeleteUploadedDocumentCommand, Unit>
{
    public async Task<Unit> HandleAsync(DeleteUploadedDocumentCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Upload);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);
        var document = await DocumentAsync(request, cancellationToken);

        var set = new ImportedDocumentSet(
            KnowledgeSourceKeys.Of(KnowledgeSourceType.Upload, request.KnowledgeSourceId),
            [],
            ImportedDocumentRemoval.PartialSet)
        {
            RemovePaths = [document.Path],
            WipeRemoved = true,
            Precondition = (context, token) => UploadSource.RequireDocumentAsync(context, request.KnowledgeSourceId, request.DocumentId, token),
            SaveAsync = (context, changes, token) => securityAudit.SaveWithEventsAsync(
                context,
                () => changes
                    .Select(x => new SecurityAuditEntry(SecurityAuditActions.DocumentArchived)
                        .On(SecurityAuditResources.KnowledgeSource, request.KnowledgeSourceId)
                        .InProject(document.ProjectId)
                        .With(new SecurityAuditDetails()
                            .Add("documentId", x.Document.Id))),
                token)
        };

        var written = await writer.WriteAsync(document.ProjectId, [set], cancellationToken);
        if (written.KnowledgeSourceGone)
        {
            throw new BeaconNotFoundException(UploadSource.SourceNotFoundMessage);
        }

        return Unit.Value;
    }

    private async Task<UploadedDocumentPath> DocumentAsync(DeleteUploadedDocumentCommand request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await UploadSource.RequireDocumentAsync(context, request.KnowledgeSourceId, request.DocumentId, cancellationToken);
    }
}

/// <summary>
/// Deletes an uploaded document for good: it is archived, its title and text are wiped, and its chunks and vectors are
/// deleted, in one save. Its row and file name stay until the source is removed, so a later upload of the name writes the
/// same document again. Same access as <see cref="UploadDocumentCommand"/>; 404 when the source has no such document.
/// </summary>
public record DeleteUploadedDocumentCommand(
    int KnowledgeSourceId,
    [property: ProjectScopeExempt("a document of KnowledgeSourceId: the handler reads it only within that source")] int DocumentId)
    : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];
}
