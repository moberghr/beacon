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

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class DeleteQuestionAnswerHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeDocumentWriter writer,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit)
    : IRequestHandler<DeleteQuestionAnswerCommand, Unit>
{
    public async Task<Unit> HandleAsync(DeleteQuestionAnswerCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.QuestionAnswers);
        var pair = await PairAsync(request, cancellationToken);

        var set = QuestionAnswerInput.Set(pair.KnowledgeSourceId, []) with
        {
            RemovePaths = [pair.Path],
            WipeRemoved = true,
            Precondition = (context, token) => QuestionAnswerSource.RequirePairAsync(context, request.ProjectId, request.DocumentId, token),
            SaveAsync = (context, changes, token) => securityAudit.SaveWithEventsAsync(
                context,
                () => changes
                    .Select(x => new SecurityAuditEntry(SecurityAuditActions.QuestionAnswerDeleted)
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

        return Unit.Value;
    }

    private async Task<StoredPair> PairAsync(DeleteQuestionAnswerCommand request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await QuestionAnswerSource.RequirePairAsync(context, request.ProjectId, request.DocumentId, cancellationToken);
    }
}

/// <summary>
/// Deletes a pair for good: it is archived, its question, answer and link are wiped, and its chunks and vectors are deleted,
/// in one save. Same access as <see cref="CreateQuestionAnswerCommand"/>; 404 when the project has no such pair.
/// </summary>
public record DeleteQuestionAnswerCommand(
    int ProjectId,
    [property: ProjectScopeExempt("a document of ProjectId: the handler reads the pair only within that project")] int DocumentId)
    : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Curate)
    ];
}
