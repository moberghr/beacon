using Beacon.Core.Data;
using Beacon.Core.HostDocs;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;

namespace Beacon.Core.Handlers.Projects;

internal sealed class GetImportedDocumentsHandler(IDbContextFactory<BeaconContext> contextFactory, IDocumentAudienceResolver audiences)
    : IRequestHandler<GetImportedDocumentsQuery, GetImportedDocumentsResult>
{
    public async Task<GetImportedDocumentsResult> Handle(GetImportedDocumentsQuery request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var documents = await ImportedDocumentQueries.ListForProject(context, request.ProjectId, audiences.Highest)
            .ToListAsync(cancellationToken);

        return new GetImportedDocumentsResult(documents);
    }
}

/// <summary>
/// The imported documents of a project — host-shipped (ExposeDocs) and synced from a knowledge source — without their
/// content. A knowledge source's document also carries its source id, the page link as stored, its version and when it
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
