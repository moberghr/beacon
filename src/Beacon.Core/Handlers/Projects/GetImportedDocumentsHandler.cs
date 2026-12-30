using Beacon.Core.Data;
using Beacon.Core.HostDocs;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.Projects;

internal sealed class GetImportedDocumentsHandler(IDbContextFactory<BeaconContext> contextFactory, IDocumentAudienceResolver audiences, IDocChunkIndexingService? docChunkIndexing = null)
    : IRequestHandler<GetImportedDocumentsQuery, GetImportedDocumentsResult>
{
    public async Task<GetImportedDocumentsResult> HandleAsync(GetImportedDocumentsQuery request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var documents = await ImportedDocumentQueries.ListForProject(context, request.ProjectId, audiences.Highest)
            .ToListAsync(cancellationToken);

        var states = await ImportedDocumentIndexing.StatesAsync(context, docChunkIndexing, request.ProjectId, null, cancellationToken);

        return new GetImportedDocumentsResult(documents
            .Select(x => x with { Indexing = states.Of(x.Id) })
            .ToList());
    }
}

/// <summary>
/// The imported documents of a project — host-shipped (ExposeDocs) and synced from a knowledge source — without their
/// content, each with its indexing state. A knowledge source's document also carries its source id, the page link as stored, its version and when it
/// was last modified there (all null for a host document). It is the reader's view of what agents are served, so a disabled
/// or removed knowledge source's documents are left out; the Knowledge tab's source list still counts them.
/// </summary>
public record GetImportedDocumentsQuery(int ProjectId) : IRequest<GetImportedDocumentsResult>, IProjectAuthorizedRequest, IServesImportedDocuments
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Read)
    ];
}

public record GetImportedDocumentsResult(List<ImportedDocumentSummary> Documents);
