using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources.Uploads;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class GetUploadedDocumentsHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IDocumentAudienceResolver audiences,
    IBackgroundTaskService backgroundTasks,
    TimeProvider timeProvider)
    : IRequestHandler<GetUploadedDocumentsQuery, PagedList<UploadedDocumentItem>>
{
    public async Task<PagedList<UploadedDocumentItem>> HandleAsync(GetUploadedDocumentsQuery request, CancellationToken cancellationToken)
    {
        await WaitingUploadCleanup.RunAsync(contextFactory, backgroundTasks, request.KnowledgeSourceId, timeProvider, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await ListQuery(context, request.KnowledgeSourceId, audiences.Highest)
            .ToPagedListAsync(request, cancellationToken, defaultSort: "fileName");
    }

    /// <summary>The documents of an upload source a call serving <paramref name="audience"/> is served now, without their text.</summary>
    internal static IQueryable<UploadedDocumentItem> ListQuery(BeaconContext context, int knowledgeSourceId, DocumentAudienceScope audience)
    {
        return context.ProjectImportedDocuments
            .Where(x => x.KnowledgeSourceId == knowledgeSourceId)
            .Where(x => x.KnowledgeSource!.Type == KnowledgeSourceType.Upload)
            .WhereServed(audience)
            .Select(x =>
                new UploadedDocumentItem
                {
                    Id = x.Id,
                    FileName = x.Path,
                    Title = x.Title,
                    ContentBytes = x.ContentBytes,
                    UploadedTime = x.ImportedTime
                });
    }
}

/// <summary>
/// The documents of an upload source, a page at a time (20 by default), sorted by file name unless the request names a
/// sort. Empty while the source is disabled: its documents are stored and not served. Needs Read on the source's project.
/// </summary>
public record GetUploadedDocumentsQuery : ListRequest, IRequest<PagedList<UploadedDocumentItem>>, IProjectAuthorizedRequest, IServesImportedDocuments
{
    public int KnowledgeSourceId { get; init; }

    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Read)
    ];
}

/// <summary>One uploaded document: <see cref="ContentBytes"/> is the size of its text, not of the file.</summary>
public sealed record UploadedDocumentItem
{
    public required int Id { get; init; }

    public required string FileName { get; init; }

    public required string Title { get; init; }

    public int? ContentBytes { get; init; }

    public required DateTime UploadedTime { get; init; }
}
