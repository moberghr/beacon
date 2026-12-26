using Warp.Core.Handlers;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class GetKnowledgeSourceSyncHandler(IBackgroundTaskService backgroundTasks)
    : IRequestHandler<GetKnowledgeSourceSyncQuery, BackgroundTaskStatus?>
{
    public Task<BackgroundTaskStatus?> HandleAsync(GetKnowledgeSourceSyncQuery request, CancellationToken cancellationToken)
        => backgroundTasks.GetStatusAsync(BackgroundTaskKind.KnowledgeSourceSync, request.KnowledgeSourceId, request.TaskId, cancellationToken);
}

/// <summary>
/// The state of a sync of the knowledge source (<see cref="StartKnowledgeSourceSyncCommand"/>), or null when the source has
/// no sync task with that id. A finished sync's warning count is the pages it left out because of a read restriction or
/// kept as plain text. Needs Read on the source's project.
/// </summary>
public record GetKnowledgeSourceSyncQuery(
    int KnowledgeSourceId,
    [property: ProjectScopeExempt("read only together with its knowledge source: a task of another source is not found")] int TaskId)
    : IRequest<BackgroundTaskStatus?>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Read)
    ];
}
