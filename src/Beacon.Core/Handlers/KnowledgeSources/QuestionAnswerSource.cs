using Microsoft.EntityFrameworkCore;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>
/// The one knowledge source that holds a project's question-and-answer pairs. It is created with the first pair (a unique
/// index allows one live source of the type per project), and disabled or removed like any other source.
/// </summary>
internal static class QuestionAnswerSource
{
    internal const string Name = "Questions and answers";

    internal const string DisabledMessage = "The questions and answers of this project are disabled: enable the source to change them.";

    internal const string PairNotFoundMessage = "Question and answer not found.";

    private const string BusyMessage = "Someone else is changing this project's knowledge sources: try again.";

    private const int MaxAttempts = 3;

    /// <summary>The id of the project's source, created when there is none; 409 while it is disabled.</summary>
    public static async Task<int> EnsureAsync(
        IDbContextFactory<BeaconContext> contextFactory,
        ISecurityAuditRecorder securityAudit,
        int projectId,
        string? createdByUserId,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

            var existing = await context.ProjectKnowledgeSources
                .Where(x => x.ProjectId == projectId)
                .Where(x => x.Type == KnowledgeSourceType.QuestionAnswers)
                .Select(x =>
                    new
                    {
                        x.Id,
                        x.DisabledTime
                    })
                .FirstOrDefaultAsync(cancellationToken);
            if (existing != null)
            {
                return existing.DisabledTime == null
                    ? existing.Id
                    : throw new BeaconConflictException(DisabledMessage);
            }

            var source = new ProjectKnowledgeSource
            {
                ProjectId = projectId,
                Type = KnowledgeSourceType.QuestionAnswers,
                Name = await FreeNameAsync(context, projectId, cancellationToken),
                CreatedByUserId = createdByUserId
            };

            context.ProjectKnowledgeSources.Add(source);
            try
            {
                await securityAudit.SaveWithEventsAsync(
                    context,
                    () =>
                    [
                        new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceCreated)
                            .On(SecurityAuditResources.KnowledgeSource, source.Id)
                            .InProject(projectId)
                    ],
                    cancellationToken);

                return source.Id;
            }
            catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
            {
                // Someone else added the first pair, or took the name, between the reads above and this save: read again.
                if (attempt == MaxAttempts)
                {
                    throw new BeaconConflictException(BusyMessage, ex);
                }
            }
        }
    }

    /// <summary>Refuses (409) while the source is disabled. Run in the write's transaction, once the source's row is taken.</summary>
    public static async Task RequireEnabledAsync(BeaconContext context, int knowledgeSourceId, CancellationToken cancellationToken)
    {
        var disabled = await context.ProjectKnowledgeSources
            .Where(x => x.Id == knowledgeSourceId)
            .Where(x => x.DisabledTime != null)
            .AnyAsync(cancellationToken);
        if (disabled)
        {
            throw new BeaconConflictException(DisabledMessage);
        }
    }

    /// <summary>
    /// A live pair of the project, to change or delete: 404 when the project has no such pair (another project's, another
    /// source's document and a deleted one included), 409 while the source is disabled. Read before the write, and again in
    /// its transaction, so a pair deleted meanwhile is not brought back.
    /// </summary>
    public static async Task<StoredPair> RequirePairAsync(
        BeaconContext context,
        int projectId,
        int documentId,
        CancellationToken cancellationToken)
    {
        var pair = await context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Id == documentId)
            .Where(x => x.KnowledgeSource!.Type == KnowledgeSourceType.QuestionAnswers)
            .Select(x =>
                new
                {
                    x.Path,
                    KnowledgeSourceId = x.KnowledgeSource!.Id,
                    x.KnowledgeSource.DisabledTime
                })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BeaconNotFoundException(PairNotFoundMessage);
        if (pair.DisabledTime != null)
        {
            throw new BeaconConflictException(DisabledMessage);
        }

        return new StoredPair(pair.KnowledgeSourceId, pair.Path);
    }

    // The name is unique among the project's live sources, and another source may already carry it.
    private static async Task<string> FreeNameAsync(BeaconContext context, int projectId, CancellationToken cancellationToken)
    {
        var taken = await context.ProjectKnowledgeSources
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Name.StartsWith(Name))
            .Select(x => x.Name)
            .ToListAsync(cancellationToken);

        return Enumerable.Range(1, taken.Count + 1)
            .Select(x => x == 1 ? Name : $"{Name} {x}")
            .First(x => !taken.Contains(x, StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>Where a pair is stored: its source and its path under the source's key (generated, no text of the pair).</summary>
internal sealed record StoredPair(int KnowledgeSourceId, string Path);
