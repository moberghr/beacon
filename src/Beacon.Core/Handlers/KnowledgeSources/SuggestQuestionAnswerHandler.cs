using Warp.Core.Handlers;
using Beacon.Core.Authorization;
using Beacon.Core.KnowledgeSources.Suggestions;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class SuggestQuestionAnswerHandler(IKnowledgeSuggestionService suggestions) : IRequestHandler<SuggestQuestionAnswerCommand, Unit>
{
    public async Task<Unit> HandleAsync(SuggestQuestionAnswerCommand request, CancellationToken cancellationToken)
    {
        await suggestions.SuggestAsync(request.ProjectId, request.Question, request.Answer, request.Link, cancellationToken);

        return Unit.Value;
    }
}

/// <summary>
/// Suggests a question-and-answer pair, for the project's curators to review. Never served until one accepts it. Same access
/// and refusals as <see cref="ReportKnowledgeGapCommand"/>, and the same limits on the text as a pair a curator writes.
/// </summary>
public record SuggestQuestionAnswerCommand(int ProjectId, string Question, string Answer, string? Link) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Read)
    ];

    // The compiler-generated ToString prints every member; submitted text is printed redacted (§1.11).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"ProjectId = {ProjectId}, Question = {RedactedPrint.Of(Question)}, Answer = {RedactedPrint.Of(Answer)}, Link = {RedactedPrint.Of(Link)}");

        return true;
    }
}
