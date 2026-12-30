using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class UpdateQuestionAnswerHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeDocumentWriter writer,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    IDocChunkIndexingService? docChunkIndexing = null)
    : IRequestHandler<UpdateQuestionAnswerCommand, QuestionAnswerSaved>
{
    public async Task<QuestionAnswerSaved> HandleAsync(UpdateQuestionAnswerCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.QuestionAnswers);
        var text = QuestionAnswerInput.Text(request.Question, request.Answer, request.Link, options.Value.QuestionAnswers);
        var pair = await PairAsync(request, cancellationToken);

        var document = QuestionAnswerInput.Document(pair.Path, pair.KnowledgeSourceId, text);
        var set = QuestionAnswerInput.Set(pair.KnowledgeSourceId, [document]) with
        {
            Limits = QuestionAnswerInput.Limits(options.Value),
            Precondition = (context, token) => QuestionAnswerSource.RequirePairAsync(context, request.ProjectId, request.DocumentId, token),
            SaveAsync = (context, changes, token) => securityAudit.SaveWithEventsAsync(
                context,
                () => changes
                    .Select(x => new SecurityAuditEntry(SecurityAuditActions.QuestionAnswerUpdated)
                        .On(SecurityAuditResources.KnowledgeSource, pair.KnowledgeSourceId)
                        .InProject(request.ProjectId)
                        .With(new SecurityAuditDetails()
                            .Add("documentId", x.Document.Id))),
                token)
        };

        var written = await writer.WriteAsync(request.ProjectId, [set], cancellationToken);
        if (written.KnowledgeSourceGone)
        {
            throw new BeaconNotFoundException(QuestionAnswerSource.PairNotFoundMessage);
        }

        // An unchanged pair may still wait for the job of the write before it.
        var pending = written.Updated > 0
            ? written.IndexingPending
            : await ImportedDocumentIndexing.IsPendingAsync(contextFactory, docChunkIndexing, request.ProjectId, request.DocumentId, cancellationToken);

        return new QuestionAnswerSaved(request.DocumentId, written.ReindexFailed, pending);
    }

    private async Task<StoredPair> PairAsync(UpdateQuestionAnswerCommand request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await QuestionAnswerSource.RequirePairAsync(context, request.ProjectId, request.DocumentId, cancellationToken);
    }
}

/// <summary>
/// Replaces a pair's question, answer and link (none removes it). Same access as <see cref="CreateQuestionAnswerCommand"/>;
/// 404 when the project has no such pair. A pair saved as it was changes and records nothing.
/// </summary>
public record UpdateQuestionAnswerCommand(
    int ProjectId,
    [property: ProjectScopeExempt("a document of ProjectId: the handler reads the pair only within that project")] int DocumentId,
    string Question,
    string Answer,
    string? Link)
    : IRequest<QuestionAnswerSaved>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Curate)
    ];

    // The compiler-generated ToString prints every member; what the curator wrote is printed redacted (§1.11).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"ProjectId = {ProjectId}, DocumentId = {DocumentId}, Question = {RedactedPrint.Of(Question)}, Answer = {RedactedPrint.Of(Answer)}, Link = {RedactedPrint.Of(Link)}");

        return true;
    }
}
