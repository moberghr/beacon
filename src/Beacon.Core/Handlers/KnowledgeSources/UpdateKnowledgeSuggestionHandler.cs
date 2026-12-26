using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources.Suggestions;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services.Retention;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class UpdateKnowledgeSuggestionHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IContentRetentionPolicy contentRetentionPolicy,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit)
    : IRequestHandler<UpdateKnowledgeSuggestionCommand, Unit>
{
    public async Task<Unit> HandleAsync(UpdateKnowledgeSuggestionCommand request, CancellationToken cancellationToken)
    {
        WaitingSuggestions.RequireEnabled(options.Value);
        var question = QuestionAnswerInput.Question(request.Question);
        var answer = string.IsNullOrWhiteSpace(request.Answer) ? null : QuestionAnswerInput.Answer(request.Answer, options.Value.QuestionAnswers);
        var link = PushSourceInput.Link(request.Link);
        await WaitingSuggestions.RequireContentAllowedAsync(contentRetentionPolicy, request.ProjectId, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await securityAudit.SaveWithEventsAsync(
            context,
            () => SaveAsync(context, request, question, answer, link, cancellationToken),
            _ =>
            [
                new SecurityAuditEntry(SecurityAuditActions.KnowledgeSuggestionUpdated)
                    .On(SecurityAuditResources.KnowledgeSuggestion, request.SuggestionId)
                    .InProject(request.ProjectId)
            ],
            cancellationToken);

        return Unit.Value;
    }

    private static async Task<int> SaveAsync(
        BeaconContext context,
        UpdateKnowledgeSuggestionCommand request,
        string question,
        string? answer,
        string? link,
        CancellationToken cancellationToken)
    {
        await WaitingSuggestions.TakeProjectAsync(context, request.ProjectId, cancellationToken);
        var suggestion = await WaitingSuggestions.Of(context, request.ProjectId)
            .Where(x => x.Id == request.SuggestionId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BeaconNotFoundException(WaitingSuggestions.NotFoundMessage);
        if (answer == null && suggestion.Kind == KnowledgeSuggestionKind.Pair)
        {
            throw new BeaconValidationException(QuestionAnswerInput.AnswerMessage);
        }

        suggestion.Question = question;
        suggestion.Answer = answer;
        suggestion.Link = link;

        return await context.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Saves a curator's changes to a waiting gap or suggestion without accepting it: its question, answer (which a gap may go
/// without) and link. Later reports are compared with a gap's changed question. Needs Curate in the project; 404 when it no
/// longer waits there, 409 while the project's content lock is on.
/// </summary>
public record UpdateKnowledgeSuggestionCommand(
    int ProjectId,
    [property: ProjectScopeExempt("a suggestion of ProjectId: the handler reads it only within that project")] int SuggestionId,
    string Question,
    string? Answer,
    string? Link)
    : IRequest<Unit>, IProjectAuthorizedRequest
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
