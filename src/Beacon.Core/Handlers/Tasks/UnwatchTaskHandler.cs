using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.Handlers.Tasks;

internal sealed class UnwatchTaskHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconUserContext userContext)
    : IRequestHandler<UnwatchTaskCommand, Unit>
{
    public async Task<Unit> HandleAsync(UnwatchTaskCommand request, CancellationToken cancellationToken)
    {
        if (!userContext.IsAuthenticated || string.IsNullOrEmpty(userContext.UserId))
        {
            throw new InvalidOperationException("Authenticated user required to unwatch a task.");
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var userId = userContext.UserId;

        var watcher = await context.TaskWatchers
            .Where(x => x.QueryTaskId == request.TaskId)
            .Where(x => x.UserId == userId)
            .FirstOrDefaultAsync(cancellationToken);

        if (watcher == null)
        {
            return Unit.Value;
        }

        context.TaskWatchers.Remove(watcher);
        await context.SaveChangesAsync(cancellationToken);

        return Unit.Value;
    }
}

public record UnwatchTaskCommand(int TaskId) : IRequest<Unit>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Task(TaskId), ProjectAction.Read)
    ];
}
