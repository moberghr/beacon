using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// Runs a <see cref="BackgroundTaskKind.DocumentUpload"/> task: reads the text of the file waiting in an upload source (the
/// subject) and writes it as one of its documents, as the user who uploaded it. Before the file is decrypted, and again in
/// the write's transaction once the source's row is taken, it checks that the task was not given up meanwhile, and that the
/// user is still a ProjectAdmin of the project (or an Admin) and still holds <see cref="BeaconPermissions.DataSourceAdmin"/>. The file is loaded, decrypted and read within
/// <see cref="ExtractionTimeout"/>, at most <see cref="MaxConcurrentExtractions"/> at a time in this process. A file that is refused fails the task with its <see cref="DocumentUploadCodes"/> code. The waiting file is deleted however
/// the task ends. On record: <c>knowledge_sources.document_uploaded</c> with the write, or
/// <c>knowledge_sources.upload_failed</c> with the reason's code; ids, counts and codes only.
/// </summary>
internal sealed class DocumentUploadTaskExecutor(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeDocumentWriter writer,
    IServiceScopeFactory scopeFactory,
    IRunAsScope runAs,
    ISystemWorkScope systemWork,
    IBackgroundTaskHeartbeat heartbeat,
    IEncryptionService encryption,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    ILogger<DocumentUploadTaskExecutor> logger) : IBackgroundTaskExecutor
{
    internal const int MaxConcurrentExtractions = 2;

    /// <summary>The longest one file may take to read, once its turn has come.</summary>
    internal static readonly TimeSpan ExtractionTimeout = TimeSpan.FromMinutes(2);

    // Reading a file may hold hundreds of megabytes: a burst of uploads to several sources waits its turn, without its file.
    private static readonly SemaphoreSlim Extractions = new(MaxConcurrentExtractions, MaxConcurrentExtractions);

    public BackgroundTaskKind Kind => BackgroundTaskKind.DocumentUpload;

    public TimeSpan AbandonAfter => TimeSpan.FromMinutes(30);

    public async Task<BackgroundTaskOutcome> ExecuteAsync(BackgroundTaskContext task, CancellationToken cancellationToken)
    {
        try
        {
            return await RunAsync(task, cancellationToken);
        }
        finally
        {
            await TryDiscardAsync(task);
        }
    }

    public async Task DiscardAsync(BackgroundTaskContext task)
    {
        await using var context = await contextFactory.CreateDbContextAsync(CancellationToken.None);
        await OwnFile(context, task.TaskId).ExecuteDeleteAsync(CancellationToken.None);
    }

    /// <summary>An upload the task refused before reading the file, on record with the task and the reason's code.</summary>
    public SecurityAuditEntry? SkippedEvent(BackgroundTaskContext task, string code)
        => Event(task, code)
            .Ending(SecurityAuditOutcomes.Refused);

    /// <summary>An upload whose task failed before it ran: the job runner did not take it, or its user could not be read.</summary>
    public SecurityAuditEntry? FailedEvent(BackgroundTaskContext task, string code)
        => Event(task, code)
            .Ending(SecurityAuditOutcomes.Failure);

    /// <summary>The source's project, also once the source is disabled or removed.</summary>
    public async Task<int?> ProjectOfAsync(BackgroundTaskContext task)
    {
        await using var context = await contextFactory.CreateDbContextAsync(CancellationToken.None);

        return await context.ProjectKnowledgeSources
            .IgnoreQueryFilters()
            .Where(x => x.Id == task.SubjectId)
            .Select(x => (int?)x.ProjectId)
            .FirstOrDefaultAsync(CancellationToken.None);
    }

    // The task's outcome stands, whatever happens to its file: one left behind goes with the cleanup of left files.
    private async Task TryDiscardAsync(BackgroundTaskContext task)
    {
        try
        {
            await DiscardAsync(task);
        }
        catch (Exception ex)
        {
            logger.LogWarning("The file of upload task {TaskId} could not be deleted ({Failure}).", task.TaskId, FailureCodes.Describe(ex));
        }
    }

    private async Task<bool> HasFileAsync(int taskId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await OwnFile(context, taskId).AnyAsync(cancellationToken);
    }

    private async Task<BackgroundTaskOutcome> RunAsync(BackgroundTaskContext task, CancellationToken cancellationToken)
    {
        int? projectId = null;
        try
        {
            if (!await HasFileAsync(task.TaskId, cancellationToken))
            {
                return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.NotFound);
            }

            projectId = await ProjectAsync(task.SubjectId, cancellationToken);
            if (projectId == null)
            {
                return BackgroundTaskOutcome.Skipped(DocumentUploadCodes.SourceUnavailable);
            }

            var (file, refused) = await ReadAsync(task, projectId.Value, cancellationToken);
            if (file == null || refused != null)
            {
                return BackgroundTaskOutcome.Skipped(refused ?? BackgroundTaskFailureCodes.NotFound);
            }

            var written = await WriteAsync(task, projectId.Value, file, cancellationToken);

            return written.KnowledgeSourceGone
                ? BackgroundTaskOutcome.Skipped(DocumentUploadCodes.SourceUnavailable)
                : new BackgroundTaskOutcome(file.Text.LeftOut);
        }
        catch (BeaconValidationException ex) when (ex.Code is DocumentUploadCodes.SourceUnavailable or BackgroundTaskFailureCodes.Abandoned or BackgroundTaskFailureCodes.Forbidden)
        {
            return BackgroundTaskOutcome.Skipped(ex.Code);
        }
        catch (Exception ex)
        {
            // The message of a refusal names a rule and its limit; the task keeps only the code.
            var code = ex is BeaconValidationException { Code: { } reason } ? reason : BackgroundTaskFailureCodes.Of(ex);
            await securityAudit.RecordAsync(
                Event(task, code)
                    .InProject(projectId)
                    .Ending(SecurityAuditOutcomes.Failure),
                CancellationToken.None);

            if (ex is BeaconValidationException)
            {
                throw new BackgroundTaskFailedException(code);
            }

            throw;
        }
    }

    // Everything that holds the file, which is loaded only once its turn has come; what it returns holds the text only.
    private async Task<(ReadUpload? File, string? Refused)> ReadAsync(BackgroundTaskContext task, int projectId, CancellationToken cancellationToken)
    {
        await Extractions.WaitAsync(cancellationToken);
        try
        {
            // Given up: another upload may have started.
            if (!await heartbeat.BeatAsync(task.TaskId, cancellationToken))
            {
                return (null, BackgroundTaskFailureCodes.Abandoned);
            }

            // Asked before the wait too, which may be long.
            if (await ProjectAsync(task.SubjectId, cancellationToken) == null)
            {
                return (null, DocumentUploadCodes.SourceUnavailable);
            }

            if (!await MayUploadAsync(task, projectId, cancellationToken))
            {
                return (null, BackgroundTaskFailureCodes.Forbidden);
            }

            var upload = WaitingUpload.Read(await PayloadAsync(task.TaskId, cancellationToken), encryption);
            if (upload == null)
            {
                return (null, BackgroundTaskFailureCodes.NotFound);
            }

            using var timeout = new CancellationTokenSource(ExtractionTimeout, timeProvider);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                var text = UploadedDocumentExtractor.Extract(upload.FileName, upload.File, options.Value.Upload.MaxDocumentBytes, bounded.Token);

                return (new ReadUpload(upload.FileName, upload.Replace, upload.ExpectedAudience, text), null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new BackgroundTaskFailedException(DocumentUploadCodes.ExtractionTimeout);
            }
        }
        finally
        {
            Extractions.Release();
        }
    }

    // Whether the task's user may still upload to the project. The user is resolved in a scope of its own: this one keeps
    // the access it first read, and a task may wait long for its turn. Curate, checked at the upload, is an interactive
    // action a job's scope never holds; the role that gives it is checked instead, since Manage alone also comes with an
    // Editor's access to an open project.
    private async Task<bool> MayUploadAsync(BackgroundTaskContext task, int projectId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        if (systemWork.IsSystemWork)
        {
            services.GetRequiredService<ISystemWorkScope>().MarkAsSystemWork();
        }

        if (runAs.IsSet)
        {
            services.GetRequiredService<IRunAsScope>().RunAs(runAs.OwnerUserId);
        }

        var access = await services.GetRequiredService<IProjectAccessEvaluator>().GetScopeAsync(cancellationToken);

        return access.Allows(projectId, ProjectAction.Manage)
            && access.RoleIn(projectId) == ProjectRole.ProjectAdmin
            && await services.GetRequiredService<BackgroundTaskRequesterPermissions>().HoldsAsync(BeaconPermissions.DataSourceAdmin, task.TaskId, cancellationToken);
    }

    // The path a pushed document takes: one document of a partial set, checked again once the source's row is taken.
    private async Task<ImportedDocumentWriteResult> WriteAsync(
        BackgroundTaskContext task,
        int projectId,
        ReadUpload file,
        CancellationToken cancellationToken)
    {
        var limits = options.Value.Upload;
        var document = new ImportedDocumentInput(file.FileName, file.Text.Title, file.Text.Content, null)
        {
            KnowledgeSourceId = task.SubjectId
        };
        var set = new ImportedDocumentSet(KnowledgeSourceKeys.Of(KnowledgeSourceType.Upload, task.SubjectId), [document], ImportedDocumentRemoval.PartialSet)
        {
            Limits = new ImportedDocumentLimits(limits.MaxDocumentsPerSource, limits.MaxSourceBytes, limits.MaxChunksPerDocument, limits.MaxChunkCharactersPerDocument),
            Precondition = (context, token) => RequireWritableAsync(context, task, projectId, file, token),
            SaveAsync = (context, changes, token) => securityAudit.SaveWithEventsAsync(
                context,
                () => changes
                    .Select(x => new SecurityAuditEntry(SecurityAuditActions.DocumentUploaded)
                        .On(SecurityAuditResources.KnowledgeSource, task.SubjectId)
                        .InProject(projectId)
                        .With(new SecurityAuditDetails()
                            .Add("taskId", task.TaskId)
                            .Add("documentId", x.Document.Id)
                            .Add("outcome", x.Outcome)
                            .Add("bytes", x.Document.ContentBytes)
                            .Add("leftOut", file.Text.LeftOut))),
                token)
        };

        try
        {
            return await writer.WriteAsync(projectId, [set], cancellationToken);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            if (!TakesForAnother(await DatabaseMatchesAsync(set.SourceKey, projectId, file.FileName, cancellationToken), file.FileName))
            {
                throw;
            }

            throw new BeaconValidationException("The database takes the file name for that of another document.", DocumentUploadCodes.FileNameConflict);
        }
    }

    /// <summary>
    /// Whether one of the paths the database takes for the file's name is a different one to the writer. The same name, also a
    /// deleted document's, is updated and never inserted, so a duplicate then has another cause.
    /// </summary>
    internal static bool TakesForAnother(IEnumerable<string> matches, string fileName)
        => matches.Any(x => !x.Equals(fileName, StringComparison.OrdinalIgnoreCase));

    // Asked of the database, since its own comparison refused the name; deleted documents keep theirs.
    private async Task<List<string>> DatabaseMatchesAsync(string sourceKey, int projectId, string fileName, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectImportedDocuments
            .IgnoreQueryFilters()
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.SourceKey == sourceKey)
            .Where(x => x.Path == fileName)
            .Select(x => x.Path)
            .ToListAsync(cancellationToken);
    }

    // Under the source's row, which the writer has taken. The writer may have waited for it: whatever was true before is
    // asked again. The access is read on another connection, so before the task's row is taken, last, until the commit.
    private async Task RequireWritableAsync(BeaconContext context, BackgroundTaskContext task, int projectId, ReadUpload file, CancellationToken cancellationToken)
    {
        var audience = await context.ProjectKnowledgeSources
            .Where(x => x.Id == task.SubjectId)
            .Where(x => x.DisabledTime == null)
            .Select(x => (DocumentAudience?)x.Audience)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BeaconValidationException("The source is disabled.", DocumentUploadCodes.SourceUnavailable);

        // A change of audience writes the source's row too: it came before this, or waits until the document is stored.
        if (file.ExpectedAudience != null && file.ExpectedAudience != audience)
        {
            throw new BeaconValidationException("The source's audience changed.", DocumentUploadCodes.AudienceChanged);
        }

        // A later upload deletes a given-up task's file under the same row lock: a task without its file has lost its turn.
        if (!await OwnFile(context, task.TaskId).AnyAsync(cancellationToken))
        {
            throw new BeaconValidationException("The upload was given up.", BackgroundTaskFailureCodes.Abandoned);
        }

        if (!await MayUploadAsync(task, projectId, cancellationToken))
        {
            throw new BeaconValidationException("The user may no longer upload to the source.", BackgroundTaskFailureCodes.Forbidden);
        }

        if (!file.Replace && await UploadSource.HoldsAsync(context, projectId, task.SubjectId, file.FileName, cancellationToken))
        {
            throw new BeaconValidationException("The source already holds a document with this file name.", DocumentUploadCodes.DocumentExists);
        }

        if (!await heartbeat.BeatAsync(context, task.TaskId, cancellationToken))
        {
            throw new BeaconValidationException("The upload was given up.", BackgroundTaskFailureCodes.Abandoned);
        }
    }

    // Null while uploads are off or the source is disabled, removed or of another type.
    private async Task<int?> ProjectAsync(int knowledgeSourceId, CancellationToken cancellationToken)
    {
        if (!options.Value.Upload.Enabled)
        {
            return null;
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectKnowledgeSources
            .Where(x => x.Id == knowledgeSourceId)
            .Where(x => x.Type == KnowledgeSourceType.Upload)
            .Where(x => x.DisabledTime == null)
            .Select(x => (int?)x.ProjectId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    // The file stored for this very task: a task given up long ago never sees, or deletes, the file of a later one.
    private static IQueryable<ProjectDocumentUpload> OwnFile(BeaconContext context, int taskId)
        => context.ProjectDocumentUploads.Where(x => x.TaskId == taskId);

    private async Task<string> PayloadAsync(int taskId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await OwnFile(context, taskId)
            .Select(x => x.Payload)
            .FirstOrDefaultAsync(cancellationToken)
            ?? string.Empty;
    }

    private static SecurityAuditEntry Event(BackgroundTaskContext task, string code)
        => new SecurityAuditEntry(SecurityAuditActions.DocumentUploadFailed)
            .On(SecurityAuditResources.KnowledgeSource, task.SubjectId)
            .With(new SecurityAuditDetails()
                .Add("taskId", task.TaskId)
                .AddCode("reason", code));

    private sealed record ReadUpload(string FileName, bool Replace, DocumentAudience? ExpectedAudience, ExtractedDocument Text)
    {
        public override string ToString() => $"{nameof(ReadUpload)} {{ {RedactedPrint.Mask} }}";
    }
}
