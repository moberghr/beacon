using Microsoft.EntityFrameworkCore;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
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

    internal const string SourceRemovedMessage = "The questions and answers of this project were removed at the same moment: try again.";

    private const string BusyMessage = "Someone else is changing this project's knowledge sources: try again.";

    private const int MaxAttempts = 3;

    /// <summary>
    /// Writes a pair into the project's source, created in the same transaction when there is none: a pair that is refused
    /// or whose save fails leaves no source and no event of one behind. 409 while the source is disabled.
    /// </summary>
    public static async Task<ImportedDocumentWriteResult> WriteAsync(
        IKnowledgeDocumentWriter writer,
        ISecurityAuditRecorder securityAudit,
        int projectId,
        string? createdByUserId,
        Func<int, ImportedDocumentSet> setOf,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await writer.WriteAsync(
                    projectId,
                    async (context, token) => [setOf(await EnsureAsync(context, securityAudit, projectId, createdByUserId, token))],
                    cancellationToken);
            }
            catch (SourceTakenException ex)
            {
                // Someone else added the first pair, or took the name, between the reads and the save. The transaction
                // is over (PostgreSQL ends it at the violation), so the whole write starts again and reads their source.
                if (attempt == MaxAttempts)
                {
                    throw new BeaconConflictException(BusyMessage, ex.InnerException!);
                }
            }
        }
    }

    /// <summary>
    /// Adds a pair to the project's source. <paramref name="precondition"/> runs in the write's transaction, once the source
    /// is taken and found enabled, and <paramref name="furtherEvent"/> makes one more event from the pair's id, saved with
    /// the pair's own: all of it commits or rolls back together. An attempt that is repeated runs both again.
    /// </summary>
    public static async Task<QuestionAnswerSaved> AddPairAsync(
        IKnowledgeDocumentWriter writer,
        ISecurityAuditRecorder securityAudit,
        KnowledgeSourceOptions options,
        int projectId,
        string? createdByUserId,
        QuestionAnswerText text,
        Func<BeaconContext, CancellationToken, Task>? precondition,
        Func<int, SecurityAuditEntry>? furtherEvent,
        CancellationToken cancellationToken)
    {
        // The path identifies the pair in its source; agents see it, so it says nothing the question does not.
        var path = Guid.NewGuid().ToString("N");
        var written = await WriteAsync(
            writer,
            securityAudit,
            projectId,
            createdByUserId,
            sourceId => QuestionAnswerInput.Set(sourceId, [QuestionAnswerInput.Document(path, sourceId, text)]) with
            {
                Limits = QuestionAnswerInput.Limits(options),
                Precondition = async (context, token) =>
                {
                    await RequireEnabledAsync(context, sourceId, token);
                    if (precondition != null)
                    {
                        await precondition(context, token);
                    }
                },
                SaveAsync = (context, changes, token) => securityAudit.SaveWithEventsAsync(
                    context,
                    () => changes
                        .SelectMany(x => PairEvents(sourceId, projectId, x.Document.Id, furtherEvent)),
                    token)
            },
            cancellationToken);
        if (written.KnowledgeSourceGone)
        {
            throw new BeaconConflictException(SourceRemovedMessage);
        }

        return new QuestionAnswerSaved(written.DocumentIds.Single(), written.ReindexFailed, written.IndexingPending);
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

    private static List<SecurityAuditEntry> PairEvents(int sourceId, int projectId, int documentId, Func<int, SecurityAuditEntry>? furtherEvent)
    {
        var created = new SecurityAuditEntry(SecurityAuditActions.QuestionAnswerCreated)
            .On(SecurityAuditResources.KnowledgeSource, sourceId)
            .InProject(projectId)
            .With(new SecurityAuditDetails()
                .Add("documentId", documentId));

        return furtherEvent == null ? [created] : [created, furtherEvent(documentId)];
    }

    // The id of the project's source, created (and saved with its event, in the caller's transaction) when there is none.
    private static async Task<int> EnsureAsync(
        BeaconContext context,
        ISecurityAuditRecorder securityAudit,
        int projectId,
        string? createdByUserId,
        CancellationToken cancellationToken)
    {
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
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            throw new SourceTakenException(ex);
        }

        return source.Id;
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

/// <summary>The save of a project's new question-and-answer source met a unique index: another request created it, or took its name.</summary>
internal sealed class SourceTakenException(DbUpdateException inner) : Exception("The question-and-answer source was created by another request.", inner);
