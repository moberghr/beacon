using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// Runs a <see cref="BackgroundTaskKind.DocumentUpload"/> task: reads the text of the file waiting in an upload source (the
/// subject) and writes it as one of its documents, as the user who uploaded it. Before the file is decrypted it checks again
/// that the user may still manage the project and still holds <see cref="BeaconPermissions.DataSourceAdmin"/>. The file is
/// read within <see cref="ExtractionTimeout"/>, at most <see cref="MaxConcurrentExtractions"/> at a time in this process. A
/// file that is refused fails the task with its <see cref="DocumentUploadCodes"/> code. The waiting file is deleted however
/// the task ends. On record: <c>knowledge_sources.document_uploaded</c> with the write, or
/// <c>knowledge_sources.upload_failed</c> with the reason's code; ids, counts and codes only.
/// </summary>
internal sealed class DocumentUploadTaskExecutor(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeDocumentWriter writer,
    IProjectAccessEvaluator projectAccess,
    BackgroundTaskRequesterPermissions permissions,
    IBackgroundTaskHeartbeat heartbeat,
    IEncryptionService encryption,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider) : IBackgroundTaskExecutor
{
    internal const int MaxConcurrentExtractions = 2;

    /// <summary>The longest one file may take to read, once its turn has come.</summary>
    internal static readonly TimeSpan ExtractionTimeout = TimeSpan.FromMinutes(2);

    // Reading a file may hold tens of megabytes: a burst of uploads to several sources waits its turn.
    private static readonly SemaphoreSlim Extractions = new(MaxConcurrentExtractions, MaxConcurrentExtractions);

    public BackgroundTaskKind Kind => BackgroundTaskKind.DocumentUpload;

    public TimeSpan AbandonAfter => TimeSpan.FromMinutes(30);

    public async Task<BackgroundTaskOutcome> ExecuteAsync(BackgroundTaskContext task, CancellationToken cancellationToken)
    {
        var uploadId = await WaitingIdAsync(task.SubjectId, cancellationToken);
        if (uploadId == null)
        {
            return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.NotFound);
        }

        try
        {
            return await RunAsync(task, uploadId.Value, cancellationToken);
        }
        finally
        {
            await DeleteAsync(uploadId.Value);
        }
    }

    /// <summary>An upload the task refused before reading the file, on record with the task and the reason's code.</summary>
    public SecurityAuditEntry? SkippedEvent(BackgroundTaskContext task, string code)
        => FailedEvent(task, code)
            .Ending(SecurityAuditOutcomes.Refused);

    private async Task<BackgroundTaskOutcome> RunAsync(BackgroundTaskContext task, int uploadId, CancellationToken cancellationToken)
    {
        var projectId = await ProjectAsync(task.SubjectId, cancellationToken);
        if (projectId == null)
        {
            return BackgroundTaskOutcome.Skipped(DocumentUploadCodes.SourceUnavailable);
        }

        // Curate is an interactive action, checked at the upload; Manage is the strongest one a job's scope can hold.
        var scope = await projectAccess.GetScopeAsync(cancellationToken);
        if (!scope.Allows(projectId.Value, ProjectAction.Manage)
            || !await permissions.HoldsAsync(BeaconPermissions.DataSourceAdmin, task.TaskId, cancellationToken))
        {
            return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.Forbidden);
        }

        if (!await heartbeat.BeatAsync(task.TaskId, cancellationToken))
        {
            return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.Abandoned);
        }

        try
        {
            var upload = WaitingUpload.Read(await PayloadAsync(uploadId, cancellationToken), encryption);
            if (upload == null)
            {
                return BackgroundTaskOutcome.Skipped(BackgroundTaskFailureCodes.NotFound);
            }

            var extracted = await ExtractAsync(task, upload, cancellationToken);
            var written = await WriteAsync(task, projectId.Value, upload, extracted, cancellationToken);

            return written.KnowledgeSourceGone
                ? BackgroundTaskOutcome.Skipped(DocumentUploadCodes.SourceUnavailable)
                : new BackgroundTaskOutcome(extracted.LeftOut);
        }
        catch (BeaconValidationException ex) when (ex.Code == DocumentUploadCodes.SourceUnavailable)
        {
            return BackgroundTaskOutcome.Skipped(ex.Code);
        }
        catch (Exception ex)
        {
            // The message of a refusal names a rule and its limit; the task keeps only the code.
            var code = ex is BeaconValidationException { Code: { } refused } ? refused : BackgroundTaskFailureCodes.Of(ex);
            await securityAudit.RecordAsync(
                FailedEvent(task, code)
                    .InProject(projectId.Value)
                    .Ending(SecurityAuditOutcomes.Failure),
                CancellationToken.None);

            if (ex is BeaconValidationException)
            {
                throw new BackgroundTaskFailedException(code);
            }

            throw;
        }
    }

    private async Task<ExtractedDocument> ExtractAsync(BackgroundTaskContext task, WaitingUpload upload, CancellationToken cancellationToken)
    {
        await Extractions.WaitAsync(cancellationToken);
        try
        {
            await heartbeat.BeatAsync(task.TaskId, cancellationToken);
            using var timeout = new CancellationTokenSource(ExtractionTimeout, timeProvider);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                return UploadedDocumentExtractor.Extract(upload.FileName, upload.File, options.Value.Upload.MaxDocumentBytes, bounded.Token);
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

    // The path a pushed document takes: one document of a partial set, checked again once the source's row is taken.
    private Task<ImportedDocumentWriteResult> WriteAsync(
        BackgroundTaskContext task,
        int projectId,
        WaitingUpload upload,
        ExtractedDocument extracted,
        CancellationToken cancellationToken)
    {
        var limits = options.Value.Upload;
        var document = new ImportedDocumentInput(upload.FileName, extracted.Title, extracted.Content, null)
        {
            KnowledgeSourceId = task.SubjectId
        };
        var set = new ImportedDocumentSet(KnowledgeSourceKeys.Of(KnowledgeSourceType.Upload, task.SubjectId), [document], ImportedDocumentRemoval.PartialSet)
        {
            Limits = new ImportedDocumentLimits(limits.MaxDocumentsPerSource, limits.MaxSourceBytes, limits.MaxChunksPerDocument, limits.MaxChunkCharactersPerDocument),
            Precondition = (context, token) => RequireWritableAsync(context, task.SubjectId, upload, token),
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
                            .Add("leftOut", extracted.LeftOut))),
                token)
        };

        return writer.WriteAsync(projectId, [set], cancellationToken);
    }

    private static async Task RequireWritableAsync(BeaconContext context, int knowledgeSourceId, WaitingUpload upload, CancellationToken cancellationToken)
    {
        var writable = await context.ProjectKnowledgeSources
            .Where(x => x.Id == knowledgeSourceId)
            .Where(x => x.DisabledTime == null)
            .AnyAsync(cancellationToken);
        if (!writable)
        {
            throw new BeaconValidationException("The source is disabled.", DocumentUploadCodes.SourceUnavailable);
        }

        if (upload.Replace)
        {
            return;
        }

        // Matched here, not in SQL: the writer compares paths ignoring case, which lower() may not do for every letter.
        var paths = await context.ProjectImportedDocuments
            .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
            .Select(x => x.Path)
            .ToListAsync(cancellationToken);
        if (paths.Contains(upload.FileName, StringComparer.OrdinalIgnoreCase))
        {
            throw new BeaconValidationException("The source already holds a document with this file name.", DocumentUploadCodes.DocumentExists);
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

    private async Task<int?> WaitingIdAsync(int knowledgeSourceId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectDocumentUploads
            .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<string> PayloadAsync(int uploadId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectDocumentUploads
            .Where(x => x.Id == uploadId)
            .Select(x => x.Payload)
            .FirstOrDefaultAsync(cancellationToken)
            ?? string.Empty;
    }

    private async Task DeleteAsync(int uploadId)
    {
        await using var context = await contextFactory.CreateDbContextAsync(CancellationToken.None);
        await context.ProjectDocumentUploads
            .Where(x => x.Id == uploadId)
            .ExecuteDeleteAsync(CancellationToken.None);
    }

    private static SecurityAuditEntry FailedEvent(BackgroundTaskContext task, string code)
        => new SecurityAuditEntry(SecurityAuditActions.DocumentUploadFailed)
            .On(SecurityAuditResources.KnowledgeSource, task.SubjectId)
            .With(new SecurityAuditDetails()
                .Add("taskId", task.TaskId)
                .AddCode("reason", code));
}
