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

internal sealed class ArchivePushedDocumentHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeDocumentWriter writer,
    IBeaconActorAccessor actorAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<ArchivePushedDocumentHandler> logger)
    : IRequestHandler<ArchivePushedDocumentCommand, Unit>
{
    public async Task<Unit> HandleAsync(ArchivePushedDocumentCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Push);
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        var sourceId = await SourceIdAsync(request, actor, cancellationToken);
        var path = PushSourceInput.Path(request.Path);

        var set = new ImportedDocumentSet(KnowledgeSourceKeys.Of(KnowledgeSourceType.Push, sourceId), [], ImportedDocumentRemoval.PartialSet)
        {
            RemovePaths = [path],
            WipeRemoved = true,
            Precondition = (context, token) => PushSourceAccess.RequireWritableAsync(context, actor, request.ProjectId, request.SourceKey, logger, token),
            SaveAsync = (context, changes, token) => securityAudit.SaveWithEventsAsync(
                context,
                () => changes
                    .Select(x => new SecurityAuditEntry(SecurityAuditActions.DocumentArchived)
                        .On(SecurityAuditResources.KnowledgeSource, sourceId)
                        .InProject(request.ProjectId)
                        .With(new SecurityAuditDetails()
                            .Add("documentId", x.Document.Id))),
                token)
        };

        var written = await writer.WriteAsync(request.ProjectId, [set], cancellationToken);
        if (written.KnowledgeSourceGone)
        {
            throw new BeaconNotFoundException(PushSourceAccess.SourceNotFoundMessage);
        }

        if (written.Removed == 0)
        {
            throw new BeaconNotFoundException("Document not found.");
        }

        return Unit.Value;
    }

    private async Task<int> SourceIdAsync(ArchivePushedDocumentCommand request, BeaconActor actor, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await PushSourceAccess.RequireWritableAsync(context, actor, request.ProjectId, request.SourceKey, logger, cancellationToken);
    }
}

/// <summary>
/// Archives the document at <paramref name="Path"/> of the push source <paramref name="SourceKey"/> names: agents and
/// search no longer get it, its title, content, front matter and link are wiped, and its chunks and vectors are deleted, in
/// one save. The row and its path stay, so a later push of the path writes the same document again. Same access as
/// <see cref="PushDocumentCommand"/>; 404 when the source holds no live document at the path.
/// </summary>
public record ArchivePushedDocumentCommand(int ProjectId, string SourceKey, string Path) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Write)
    ];

    // The compiler-generated ToString prints every member; what the caller wrote is printed redacted (§1.11).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"ProjectId = {ProjectId}, SourceKey = {RedactedPrint.Of(SourceKey)}, Path = {RedactedPrint.Of(Path)}");

        return true;
    }
}
