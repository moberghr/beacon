using Warp.Core.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Beacon.Core.HostDocs;

namespace Beacon.Core.Authorization.ProjectAccess;

/// <summary>
/// Runs the <see cref="IProjectAuthorizedRequest.ProjectChecks"/> of every request that declares them before its handler
/// (404 for an unreadable or missing resource, 403 for a refused action). Other requests pass through untouched; the
/// authorizer is resolved only for a request that declares checks. Before that, a caller whose highest document audience is
/// narrower than the project is refused (403, audited) every request that is not marked <see cref="IServesImportedDocuments"/>,
/// so a route or host code that forgets the caller's audience fails closed. The narrower of the credential and the audience
/// resolver decides; a marked request filters by the resolver alone, so it is refused when that is the wider one.
/// </summary>
internal sealed class ProjectAuthorizationBehavior<TRequest, TResponse>(IServiceProvider services)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public async Task<TResponse> HandleAsync(
        TRequest request,
        RequestHandlerDelegate<TRequest, TResponse> next,
        CancellationToken cancellationToken)
    {
        var audience = services.GetRequiredService<IDocumentAudienceResolver>();
        var caller = services.GetRequiredService<IBeaconRequestPrincipal>().User;
        if (DocumentAudienceResolver.IsDocumentsOnly(audience, caller)
            && (request is not IServesImportedDocuments || !DocumentAudienceResolver.ServesNoMoreThan(audience, caller)))
        {
            throw await services
                .GetRequiredService<DocumentAudienceRefusals>()
                .RefuseAsync("request", caller, cancellationToken);
        }

        if (request is IProjectAuthorizedRequest authorized)
        {
            await services
                .GetRequiredService<ProjectRequestAuthorizer>()
                .DemandAsync(authorized.ProjectChecks, cancellationToken);
        }

        return await next(request, cancellationToken);
    }
}
