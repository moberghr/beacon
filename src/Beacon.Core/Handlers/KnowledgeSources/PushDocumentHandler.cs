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
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class PushDocumentHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeDocumentWriter writer,
    IBeaconActorAccessor actorAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<PushDocumentHandler> logger,
    IDocChunkIndexingService? docChunkIndexing = null)
    : IRequestHandler<PushDocumentCommand, PushDocumentResult>
{
    internal const string PathTakenMessage = "Another document of this source has a path the database does not tell apart from this one.";

    public async Task<PushDocumentResult> HandleAsync(PushDocumentCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Push);
        var limits = options.Value.Push;
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        var sourceId = await SourceIdAsync(request, actor, cancellationToken);

        var document = new ImportedDocumentInput(
            PushSourceInput.Path(request.Path),
            PushSourceInput.Title(request.Title),
            PushSourceInput.Content(request.Content, limits),
            null)
        {
            KnowledgeSourceId = sourceId,
            SourceUrl = PushSourceInput.Link(request.Link)
        };
        var set = new ImportedDocumentSet(KnowledgeSourceKeys.Of(KnowledgeSourceType.Push, sourceId), [document], ImportedDocumentRemoval.PartialSet)
        {
            Limits = new ImportedDocumentLimits(limits.MaxDocumentsPerSource, limits.MaxSourceBytes, limits.MaxChunksPerDocument, limits.MaxChunkCharactersPerDocument),
            Precondition = (context, token) => PushSourceAccess.RequireWritableAsync(context, actor, request.ProjectId, request.SourceKey, logger, token),
            SaveAsync = (context, changes, token) => securityAudit.SaveWithEventsAsync(
                context,
                () => changes
                    .Select(x => new SecurityAuditEntry(SecurityAuditActions.DocumentPushed)
                        .On(SecurityAuditResources.KnowledgeSource, sourceId)
                        .InProject(request.ProjectId)
                        .With(new SecurityAuditDetails()
                            .Add("documentId", x.Document.Id)
                            .Add("outcome", x.Outcome)
                            .Add("bytes", x.Document.ContentBytes))),
                token)
        };

        ImportedDocumentWriteResult written;
        try
        {
            written = await writer.WriteAsync(request.ProjectId, [set], cancellationToken);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // SQL Server's collation takes some paths for equal (full-width letters) that the writer's comparison tells apart.
            throw new BeaconConflictException(PathTakenMessage, ex);
        }

        if (written.KnowledgeSourceGone)
        {
            throw new BeaconNotFoundException(PushSourceAccess.SourceNotFoundMessage);
        }

        var outcome = written.Added > 0
            ? PushDocumentOutcomes.Added
            : written.Updated > 0 ? PushDocumentOutcomes.Updated : PushDocumentOutcomes.Unchanged;

        // An unchanged document may still wait for the job of the write before it.
        var documentId = written.DocumentIds.Single();
        var pending = outcome == PushDocumentOutcomes.Unchanged
            ? await ImportedDocumentIndexing.IsPendingAsync(contextFactory, docChunkIndexing, request.ProjectId, documentId, cancellationToken)
            : written.IndexingPending;

        return new PushDocumentResult(documentId, outcome, written.ReindexFailed, pending);
    }

    private async Task<int> SourceIdAsync(PushDocumentCommand request, BeaconActor actor, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await PushSourceAccess.RequireWritableAsync(context, actor, request.ProjectId, request.SourceKey, logger, cancellationToken);
    }
}

/// <summary>
/// Writes one document (Markdown) into the push source <paramref name="SourceKey"/> names: added, or replaced when the
/// source already holds <paramref name="Path"/> (compared ignoring case); a document archived earlier is live again. Only
/// an API key the source names, limited to this project, whose owner may write in the project, may write; anyone else is
/// refused (403), a disabled source answers 409, and the whole surface is refused while <c>Beacon:KnowledgeSources:Push:Enabled</c> is off. The document is
/// served to agents as external text. An identical document changes and records nothing.
/// </summary>
public record PushDocumentCommand(int ProjectId, string SourceKey, string Path, string Title, string Content, string? Link)
    : IRequest<PushDocumentResult>, IProjectAuthorizedRequest
{
    // A key never does more in the project than its owner may; which keys may write to the source is its own list.
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Write)
    ];

    // The compiler-generated ToString prints every member; what the caller wrote is printed redacted (§1.11).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"ProjectId = {ProjectId}, SourceKey = {RedactedPrint.Of(SourceKey)}, Path = {RedactedPrint.Of(Path)}, Title = {RedactedPrint.Of(Title)}, Content = {RedactedPrint.Of(Content)}, Link = {RedactedPrint.Of(Link)}");

        return true;
    }
}

/// <summary>What a push did (<see cref="PushDocumentResult.Outcome"/>).</summary>
public static class PushDocumentOutcomes
{
    public const string Added = "added";

    public const string Updated = "updated";

    public const string Unchanged = "unchanged";
}

/// <summary>
/// The document's id and what happened to it: <c>added</c>, <c>updated</c> or <c>unchanged</c>. With
/// <paramref name="IndexingPending"/> the document is saved and found by keyword, and its embeddings follow in a background
/// job, or, with <paramref name="ReindexFailed"/>, with the recurring re-index.
/// </summary>
public record PushDocumentResult(int DocumentId, string Outcome, bool ReindexFailed, bool IndexingPending);
