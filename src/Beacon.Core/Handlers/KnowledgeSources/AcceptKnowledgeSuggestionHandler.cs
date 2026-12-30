using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources.Suggestions;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class AcceptKnowledgeSuggestionHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeDocumentWriter writer,
    IBeaconActorAccessor actorAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit)
    : IRequestHandler<AcceptKnowledgeSuggestionCommand, QuestionAnswerSaved>
{
    public async Task<QuestionAnswerSaved> HandleAsync(AcceptKnowledgeSuggestionCommand request, CancellationToken cancellationToken)
    {
        WaitingSuggestions.RequireEnabled(options.Value);
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.QuestionAnswers);
        var text = QuestionAnswerInput.Text(request.Question, request.Answer, request.Link, options.Value.QuestionAnswers);
        await RequireWaitingAsync(request, cancellationToken);

        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        var reportCount = 0;

        return await QuestionAnswerSource.AddPairAsync(
            writer,
            securityAudit,
            options.Value,
            request.ProjectId,
            actor.UserId,
            text,
            async (context, token) => reportCount = await WaitingSuggestions.RemoveAsync(context, request.ProjectId, request.SuggestionId, token),
            documentId => new SecurityAuditEntry(SecurityAuditActions.KnowledgeSuggestionAccepted)
                .On(SecurityAuditResources.KnowledgeSuggestion, request.SuggestionId)
                .InProject(request.ProjectId)
                .With(new SecurityAuditDetails()
                    .Add("documentId", documentId)
                    .Add("reportCount", reportCount)),
            cancellationToken);
    }

    // Before the write, which chunks the text; checked again in its transaction, where the row is deleted.
    private async Task RequireWaitingAsync(AcceptKnowledgeSuggestionCommand request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var waits = await WaitingSuggestions.Of(context, request.ProjectId)
            .Where(x => x.Id == request.SuggestionId)
            .AnyAsync(cancellationToken);
        if (!waits)
        {
            throw new BeaconNotFoundException(WaitingSuggestions.NotFoundMessage);
        }
    }
}

/// <summary>
/// Accepts a waiting gap or suggestion: the text given here, which the curator has read and may have changed, becomes a
/// question-and-answer pair, and the waiting row is deleted in the same transaction. Same access, limits and refusals as
/// <see cref="CreateQuestionAnswerCommand"/>; 404 when it no longer waits in the project, so two curators never make two pairs.
/// </summary>
public record AcceptKnowledgeSuggestionCommand(
    int ProjectId,
    [property: ProjectScopeExempt("a suggestion of ProjectId: the handler reads it only within that project")] int SuggestionId,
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
        builder.Append($"ProjectId = {ProjectId}, SuggestionId = {SuggestionId}, Question = {RedactedPrint.Of(Question)}, Answer = {RedactedPrint.Of(Answer)}, Link = {RedactedPrint.Of(Link)}");

        return true;
    }
}
