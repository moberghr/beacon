using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.KnowledgeSources.Suggestions;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class DismissKnowledgeSuggestionHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit)
    : IRequestHandler<DismissKnowledgeSuggestionCommand, Unit>
{
    public async Task<Unit> HandleAsync(DismissKnowledgeSuggestionCommand request, CancellationToken cancellationToken)
    {
        WaitingSuggestions.RequireEnabled(options.Value);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await securityAudit.SaveWithEventsAsync(
            context,
            () => WaitingSuggestions.RemoveAsync(context, request.ProjectId, request.SuggestionId, cancellationToken),
            reportCount =>
            [
                new SecurityAuditEntry(SecurityAuditActions.KnowledgeSuggestionDismissed)
                    .On(SecurityAuditResources.KnowledgeSuggestion, request.SuggestionId)
                    .InProject(request.ProjectId)
                    .With(new SecurityAuditDetails()
                        .Add("reportCount", reportCount))
            ],
            cancellationToken);

        return Unit.Value;
    }
}

/// <summary>
/// Dismisses a waiting gap or suggestion: its row and text are deleted, so the same question reported again starts a new gap.
/// Needs Curate in the project; 404 when it no longer waits there.
/// </summary>
public record DismissKnowledgeSuggestionCommand(
    int ProjectId,
    [property: ProjectScopeExempt("a suggestion of ProjectId: the handler reads it only within that project")] int SuggestionId)
    : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Curate)
    ];
}
