using Beacon.Core.Data;
using Beacon.Core.HostDocs;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.Models;
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.Projects;

internal sealed class GetImportedDocumentHandler(IDbContextFactory<BeaconContext> contextFactory, IDocumentAudienceResolver audiences, IDocChunkIndexingService? docChunkIndexing = null)
    : IRequestHandler<GetImportedDocumentQuery, GetImportedDocumentResult>
{
    public async Task<GetImportedDocumentResult> HandleAsync(GetImportedDocumentQuery request, CancellationToken cancellationToken)
    {
        var audience = audiences.Highest;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var document = await ImportedDocumentQueries.ById(context, request.ProjectId, request.DocumentId, audience)
            .FirstOrDefaultAsync(cancellationToken);

        // The same answer the project check gives for a document that does not exist, so a caller served documents only
        // cannot tell that one it may not see is there.
        if (document == null && audience.DocumentsOnly)
        {
            throw new BeaconNotFoundException($"Imported document {request.DocumentId} not found.");
        }

        if (document == null)
        {
            return new GetImportedDocumentResult(null);
        }

        var states = await ImportedDocumentIndexing.StatesAsync(context, docChunkIndexing, request.ProjectId, document.Id, cancellationToken);

        return new GetImportedDocumentResult(document with { Indexing = states.Of(document.Id) });
    }
}

/// <summary>One host-imported document of a project, with its content and indexing state. Null when it is not in that project.</summary>
public record GetImportedDocumentQuery(int ProjectId, int DocumentId) : IRequest<GetImportedDocumentResult>, IProjectAuthorizedRequest, IServesImportedDocuments
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Read),
        new(ProjectResource.ImportedDocument(DocumentId), ProjectAction.Read)
    ];
}

public record GetImportedDocumentResult(ImportedDocumentContent? Document);
