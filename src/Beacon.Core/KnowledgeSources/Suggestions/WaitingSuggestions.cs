using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Models;
using Beacon.Core.Services.Retention;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.KnowledgeSources.Suggestions;

/// <summary>
/// What every write of a project's review list shares: the deployment lock, the content lock, and the row lock that makes
/// reports, edits and decisions of one project wait for each other.
/// </summary>
internal static class WaitingSuggestions
{
    internal const string ContentLockedMessage = "This project does not keep submitted text: the content lock is on.";

    internal const string NotFoundMessage = "This suggestion is not waiting for a review.";

    internal const string ProjectNotFoundMessage = "Project not found.";

    /// <summary>Refuses while the lock is off, whoever asks.</summary>
    public static void RequireEnabled(KnowledgeSourceOptions options)
    {
        if (!options.Suggestions.Enabled)
        {
            throw new KnowledgeSourceRefusedException(KnowledgeSourceHostPolicy.SuggestionsDisabledMessage);
        }
    }

    /// <summary>
    /// Refuses (409) to store text while the project's content lock is on: the save would strip it
    /// (<c>ContentRetentionInterceptor</c>) and leave a row nobody can review.
    /// </summary>
    public static async Task RequireContentAllowedAsync(IContentRetentionPolicy policy, int projectId, CancellationToken cancellationToken)
    {
        var decision = await policy.ResolveAsync(projectId, cancellationToken);
        if (decision.Locked)
        {
            throw new BeaconConflictException(ContentLockedMessage);
        }
    }

    /// <summary>
    /// Takes the live project's row in the open transaction, by a no-op update that holds its lock until the transaction
    /// ends; 404 when there is no such project.
    /// </summary>
    public static async Task TakeProjectAsync(BeaconContext context, int projectId, CancellationToken cancellationToken)
    {
        var taken = await context.Projects
            .Where(x => x.Id == projectId)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.RequiresMembership, y => y.RequiresMembership), cancellationToken);
        if (taken == 0)
        {
            throw new BeaconNotFoundException(ProjectNotFoundMessage);
        }
    }

    /// <summary>The project's rows that still hold their text: one the content expiry cleared is no longer reviewable.</summary>
    public static IQueryable<ProjectKnowledgeSuggestion> Of(BeaconContext context, int projectId)
    {
        return context.ProjectKnowledgeSuggestions
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Question != string.Empty);
    }

    /// <summary>
    /// Deletes a waiting row in the open transaction, once the project's row is taken, and answers how many reports it
    /// stood for; 404 when it no longer waits (another curator decided it, or the retention job deleted it).
    /// </summary>
    public static async Task<int> RemoveAsync(BeaconContext context, int projectId, int suggestionId, CancellationToken cancellationToken)
    {
        await TakeProjectAsync(context, projectId, cancellationToken);
        var waiting = Of(context, projectId)
            .Where(x => x.Id == suggestionId);
        var reportCount = await waiting
            .Select(x => (int?)x.ReportCount)
            .FirstOrDefaultAsync(cancellationToken);
        if (reportCount == null || await waiting.ExecuteDeleteAsync(cancellationToken) == 0)
        {
            throw new BeaconNotFoundException(NotFoundMessage);
        }

        return reportCount.Value;
    }
}
