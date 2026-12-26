using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class UploadDocumentHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBackgroundTaskService backgroundTasks,
    BackgroundTaskRequesterPermissions permissions,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IEncryptionService encryption,
    IOptions<KnowledgeSourceOptions> options,
    TimeProvider timeProvider,
    ILogger<UploadDocumentHandler> logger)
    : IRequestHandler<UploadDocumentCommand, BackgroundTaskTicket>
{
    internal const string BusyMessage = "Another file is being uploaded to this source; try again when it has finished.";

    internal const string EmptyMessage = "The file is empty.";

    internal const string ExistsMessage = "The source already holds a document with this file name: upload it again with replace to overwrite it.";

    internal const string AudienceMessage = "Who can read this source changed: check who will read the file, then upload it again.";

    internal const string TookTooLongMessage = "The upload took too long to start: upload the file again.";

    internal const string UnknownAudienceMessage = "The expected audience is not one Beacon knows.";

    internal const int MaxConcurrentEncryptions = 2;

    // Encrypting a file takes many times its size in memory: a burst of uploads waits its turn with the bare files.
    private static readonly SemaphoreSlim Encryptions = new(MaxConcurrentEncryptions, MaxConcurrentEncryptions);

    public async Task<BackgroundTaskTicket> HandleAsync(UploadDocumentCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Upload);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);

        var fileName = UploadSource.FileName(request.FileName);
        if (request.ExpectedAudience is { } expected && !Enum.IsDefined(expected))
        {
            throw new BeaconValidationException(UnknownAudienceMessage);
        }

        RequireWithinSize(request.File, options.Value.Upload);
        UploadedDocumentExtractor.RequireSupported(fileName, request.File);

        int projectId;
        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            (projectId, var audience) = await UploadSource.RequireLiveAsync(context, request.KnowledgeSourceId, cancellationToken);
            if (request.ExpectedAudience != null && request.ExpectedAudience != audience)
            {
                throw new BeaconConflictException(AudienceMessage, DocumentUploadCodes.AudienceChanged);
            }

            // An early answer only: the write asks again, once the source's row is taken.
            if (!request.Replace && await UploadSource.HoldsAsync(context, projectId, request.KnowledgeSourceId, fileName, cancellationToken))
            {
                throw new BeaconConflictException(ExistsMessage, DocumentUploadCodes.DocumentExists);
            }
        }

        if (await backgroundTasks.IsActiveAsync(BackgroundTaskKind.DocumentUpload, request.KnowledgeSourceId, cancellationToken))
        {
            throw new BeaconRateLimitedException(BusyMessage);
        }

        // The job re-checks a stored role live, and relies on one the identity provider granted only shortly after the start.
        var grant = await permissions.GrantAtStartAsync(BeaconPermissions.DataSourceAdmin, cancellationToken);
        var uploadId = await ProtectAndStoreAsync(request.KnowledgeSourceId, new WaitingUpload(fileName, request.File, request.Replace, request.ExpectedAudience), cancellationToken);
        BackgroundTaskTicket? ticket = null;
        try
        {
            ticket = await backgroundTasks.StartAsync(
                BackgroundTaskKind.DocumentUpload,
                request.KnowledgeSourceId,
                taskId => new SecurityAuditEntry(SecurityAuditActions.DocumentUploadRequested)
                    .On(SecurityAuditResources.KnowledgeSource, request.KnowledgeSourceId)
                    .InProject(projectId)
                    .With(new SecurityAuditDetails()
                        .Add("taskId", taskId)
                        .Add("bytes", request.File.Length)
                        .AddCode("permissionSource", grant?.Source)),
                grant,
                (context, taskId, token) => BindAsync(context, request.KnowledgeSourceId, uploadId, taskId, token),
                cancellationToken);
        }
        finally
        {
            if (ticket == null)
            {
                await DeleteAsync(uploadId);
            }
        }

        return ticket ?? throw new BeaconRateLimitedException(BusyMessage);
    }

    private static void RequireWithinSize(byte[] file, KnowledgeSourceUploadOptions limits)
    {
        if (file.Length == 0)
        {
            throw new BeaconValidationException(EmptyMessage, DocumentUploadCodes.NoText);
        }

        if (file.Length > limits.MaxFileBytes)
        {
            throw new BeaconValidationException($"The file may be at most {limits.MaxFileBytes} bytes.", DocumentUploadCodes.FileTooLarge);
        }
    }

    // Of several uploads to one source at once only the first is encrypted: the others find its file waiting.
    private async Task<int> ProtectAndStoreAsync(int knowledgeSourceId, WaitingUpload upload, CancellationToken cancellationToken)
    {
        await Encryptions.WaitAsync(cancellationToken);
        try
        {
            await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
            {
                var waiting = await context.ProjectDocumentUploads
                    .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
                    .CountAsync(cancellationToken);
                var left = await WaitingUploadCleanup.OrphansOf(context, knowledgeSourceId, timeProvider).CountAsync(cancellationToken);
                if (waiting > left)
                {
                    throw new BeaconRateLimitedException(BusyMessage);
                }
            }

            return await StoreAsync(knowledgeSourceId, upload.Protect(encryption), cancellationToken);
        }
        finally
        {
            Encryptions.Release();
        }
    }

    // The source's row is taken first, as a removal takes it: a removed source gets no waiting file.
    private async Task<int> StoreAsync(int knowledgeSourceId, string payload, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var strategy = context.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(async () =>
            {
                context.ChangeTracker.Clear();
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

                var taken = await KnowledgeSourceRemoval.TakeLiveAsync(context, [knowledgeSourceId], null, cancellationToken);
                if (taken == 0)
                {
                    throw new BeaconNotFoundException(UploadSource.SourceNotFoundMessage);
                }

                // A file that is still needed stays, and the unique index then refuses this one.
                await WaitingUploadCleanup.OrphansOf(context, knowledgeSourceId, timeProvider).ExecuteDeleteAsync(cancellationToken);

                var upload = new ProjectDocumentUpload
                {
                    KnowledgeSourceId = knowledgeSourceId,
                    Payload = payload,
                    CreatedTime = timeProvider.GetUtcNow().UtcDateTime
                };

                context.ProjectDocumentUploads.Add(upload);
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return upload.Id;
            });
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            throw new BeaconRateLimitedException(BusyMessage);
        }
    }

    // The file is this task's from here on, whatever happens to the source's other tasks and files.
    private static async Task BindAsync(BeaconContext context, int knowledgeSourceId, int uploadId, int taskId, CancellationToken cancellationToken)
    {
        var bound = await context.ProjectDocumentUploads
            .Where(x => x.Id == uploadId)
            .Where(x => x.TaskId == null)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.TaskId, taskId), cancellationToken);
        if (bound == 0)
        {
            // Its source was removed, or it waited so long for this that it was cleaned up: no task without its file.
            await UploadSource.RequireLiveAsync(context, knowledgeSourceId, cancellationToken);
            throw new BeaconConflictException(TookTooLongMessage);
        }
    }

    private async Task DeleteAsync(int uploadId)
    {
        await using var context = await contextFactory.CreateDbContextAsync(CancellationToken.None);
        await context.ProjectDocumentUploads
            .Where(x => x.Id == uploadId)
            .ExecuteDeleteAsync(CancellationToken.None);
    }
}

/// <summary>
/// Uploads one Markdown or Word (<c>.docx</c>) file into an upload source, as a background task, and answers with its
/// ticket; <see cref="GetDocumentUploadQuery"/> reads its state. The file's name is the document's path: a file whose name
/// the source already holds is refused (409) unless <paramref name="Replace"/> is set. With
/// <paramref name="ExpectedAudience"/>, the audience the uploader was shown, a source open to another one is refused (409),
/// asked again when the document is written. A PDF, another file type, or a file
/// over <c>Beacon:KnowledgeSources:Upload:MaxFileBytes</c> is refused at once (400 with a
/// <see cref="DocumentUploadCodes"/> code); one that cannot be read fails the task with such a code. One upload per source
/// runs at a time (429). The file waits encrypted and is deleted when the task ends; only its text is kept. Same access as
/// creating the source; the task runs as the caller, whose access is checked again before the file is read.
/// </summary>
public record UploadDocumentCommand(int KnowledgeSourceId, string FileName, byte[] File, bool Replace, DocumentAudience? ExpectedAudience = null)
    : IRequest<BackgroundTaskTicket>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];

    // The compiler-generated ToString prints every member; what the caller uploaded is printed redacted (§1.11).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"KnowledgeSourceId = {KnowledgeSourceId}, FileName = {RedactedPrint.Of(FileName)}, File = {RedactedPrint.Mask}, Replace = {Replace}");

        return true;
    }
}
