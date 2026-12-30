using Warp.Core.Handlers;
using Beacon.Core.Authorization;
using Beacon.Core.KnowledgeSources.Suggestions;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class ReportKnowledgeGapHandler(IKnowledgeSuggestionService suggestions) : IRequestHandler<ReportKnowledgeGapCommand, Unit>
{
    public async Task<Unit> HandleAsync(ReportKnowledgeGapCommand request, CancellationToken cancellationToken)
    {
        await suggestions.ReportGapAsync(request.ProjectId, request.Question, cancellationToken);

        return Unit.Value;
    }
}

/// <summary>
/// Reports a question the project's knowledge did not answer, for its curators to review; a question similar to a gap that
/// already waits raises that gap's count. Never served. The answer is the same either way, so a caller learns nothing about
/// what others asked. Needs Read on the project; refused whoever asks while <c>Beacon:KnowledgeSources:Suggestions:Enabled</c>
/// is off, 409 while the project's content lock is on or its review list is full, 429 over the caller's limit.
/// </summary>
public record ReportKnowledgeGapCommand(int ProjectId, string Question) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Read)
    ];

    // The compiler-generated ToString prints every member; submitted text is printed redacted (§1.11).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"ProjectId = {ProjectId}, Question = {RedactedPrint.Of(Question)}");

        return true;
    }
}
