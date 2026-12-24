using MediatR;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class GetDocumentUploadHandler(IBackgroundTaskService backgroundTasks)
    : IRequestHandler<GetDocumentUploadQuery, BackgroundTaskStatus?>
{
    public Task<BackgroundTaskStatus?> Handle(GetDocumentUploadQuery request, CancellationToken cancellationToken)
        => backgroundTasks.GetStatusAsync(BackgroundTaskKind.DocumentUpload, request.KnowledgeSourceId, request.TaskId, cancellationToken);
}

/// <summary>
/// The state of an upload to the source (<see cref="UploadDocumentCommand"/>), or null when the source has no upload task
/// with that id. A finished upload's warning count is the parts of the file left out (images, comments, deleted or hidden
/// text). Needs Read on the source's project.
/// </summary>
public record GetDocumentUploadQuery(
    int KnowledgeSourceId,
    [property: ProjectScopeExempt("read only together with its knowledge source: a task of another source is not found")] int TaskId)
    : IRequest<BackgroundTaskStatus?>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Read)
    ];
}
