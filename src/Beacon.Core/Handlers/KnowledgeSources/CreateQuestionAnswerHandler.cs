using MediatR;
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

internal sealed class CreateQuestionAnswerHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeDocumentWriter writer,
    IBeaconActorAccessor actorAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit)
    : IRequestHandler<CreateQuestionAnswerCommand, QuestionAnswerSaved>
{
    internal const string SourceRemovedMessage = "The questions and answers of this project were removed at the same moment: try again.";

    public async Task<QuestionAnswerSaved> Handle(CreateQuestionAnswerCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.QuestionAnswers);
        var limits = options.Value.QuestionAnswers;
        var text = QuestionAnswerInput.Text(request.Question, request.Answer, request.Link, limits);
        await RequireProjectAsync(request.ProjectId, cancellationToken);

        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        var sourceId = await QuestionAnswerSource.EnsureAsync(contextFactory, securityAudit, request.ProjectId, actor.UserId, cancellationToken);

        // The path identifies the pair in its source; agents see it, so it says nothing the question does not.
        var document = QuestionAnswerInput.Document(Guid.NewGuid().ToString("N"), sourceId, text);
        var set = QuestionAnswerInput.Set(sourceId, [document]) with
        {
            Limits = new ImportedDocumentLimits(limits.MaxPairsPerProject, long.MaxValue),
            Precondition = (context, token) => QuestionAnswerSource.RequireEnabledAsync(context, sourceId, token),
            SaveAsync = (context, changes, token) => securityAudit.SaveWithEventsAsync(
                context,
                () => changes
                    .Select(x => new SecurityAuditEntry(SecurityAuditActions.QuestionAnswerCreated)
                        .On(SecurityAuditResources.KnowledgeSource, sourceId)
                        .InProject(request.ProjectId)
                        .With(new SecurityAuditDetails()
                            .Add("documentId", x.Document.Id))),
                token)
        };

        var written = await writer.WriteAsync(request.ProjectId, [set], cancellationToken);
        if (written.KnowledgeSourceGone)
        {
            throw new BeaconConflictException(SourceRemovedMessage);
        }

        return new QuestionAnswerSaved(written.DocumentIds.Single(), written.ReindexFailed);
    }

    // An Admin's project check is decided without reading the project, so its existence is checked here.
    private async Task RequireProjectAsync(int projectId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var exists = await context.Projects
            .Where(x => x.Id == projectId)
            .AnyAsync(cancellationToken);
        if (!exists)
        {
            throw new BeaconNotFoundException("Project not found.");
        }
    }
}

/// <summary>
/// Adds a question-and-answer pair to a project: one small document agents find and read like any other imported one. The
/// project's first pair also creates the knowledge source that holds them. Needs Curate in the project; refused whoever
/// asks while <c>Beacon:KnowledgeSources:QuestionAnswers:Enabled</c> is off, 409 while the source is disabled.
/// </summary>
public record CreateQuestionAnswerCommand(int ProjectId, string Question, string Answer, string? Link)
    : IRequest<QuestionAnswerSaved>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Curate)
    ];

    // The compiler-generated ToString prints every member; what the curator wrote is printed redacted (§1.11).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"ProjectId = {ProjectId}, Question = {RedactedPrint.Of(Question)}, Answer = {RedactedPrint.Of(Answer)}, Link = {RedactedPrint.Of(Link)}");

        return true;
    }
}

/// <summary>
/// The pair's id. With <paramref name="ReindexFailed"/> it is saved and found by keyword, and its embeddings follow with
/// the recurring re-index.
/// </summary>
public record QuestionAnswerSaved(int DocumentId, bool ReindexFailed);
