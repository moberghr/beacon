using Beacon.Core.HostDocs;
using Microsoft.AspNetCore.Authorization;

namespace Beacon.Api.Authentication;

/// <summary>
/// Refuses a caller that is served imported documents only (a highest document audience narrower than the project) every
/// endpoint of the <c>/beacon/api</c> group that is not marked with
/// <see cref="DocumentAudienceEndpointExtensions.ServesImportedDocuments{TBuilder}"/>: 403, audited. A new endpoint is
/// refused until someone marks it. Anonymous endpoints pass: they give a caller no more than a signed-out visitor.
/// </summary>
internal sealed class DocumentAudienceEndpointFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var metadata = httpContext.GetEndpoint()?.Metadata;
        if (!IsDocumentsOnly(httpContext)
            || metadata?.GetMetadata<IAllowAnonymous>() != null
            || (metadata?.GetMetadata<ServesImportedDocumentsMetadata>() != null
                && DocumentAudienceResolver.ServesNoMoreThan(httpContext.RequestServices.GetRequiredService<IDocumentAudienceResolver>(), httpContext.User)))
        {
            return await next(context);
        }

        return await RefuseAsync(httpContext);
    }

    /// <summary>Whether the request's caller is served imported documents only, by its credential or by the audience resolver.</summary>
    internal static bool IsDocumentsOnly(HttpContext httpContext)
    {
        return DocumentAudienceResolver.IsDocumentsOnly(httpContext.RequestServices?.GetService<IDocumentAudienceResolver>(), httpContext.User);
    }

    /// <summary>Records the refusal and gives its answer, for an endpoint outside the group that checks for itself.</summary>
    internal static async Task<IResult> RefuseAsync(HttpContext httpContext)
    {
        await httpContext.RequestServices
            .GetRequiredService<DocumentAudienceRefusals>()
            .RefuseAsync("rest_api", httpContext.User, httpContext.RequestAborted);

        return Results.Problem(
            title: "Forbidden",
            detail: DocumentAudienceRefusals.DocumentsOnlyMessage,
            statusCode: StatusCodes.Status403Forbidden);
    }
}

/// <summary>
/// Marks an endpoint that returns imported documents, filtered by the caller's audience, and nothing else. Its mediator
/// request carries <see cref="IServesImportedDocuments"/>.
/// </summary>
internal sealed class ServesImportedDocumentsMetadata
{
    public static readonly ServesImportedDocumentsMetadata Instance = new();
}

internal static class DocumentAudienceEndpointExtensions
{
    /// <summary>Opens this read endpoint to a caller served imported documents only (see <see cref="DocumentAudienceEndpointFilter"/>).</summary>
    public static TBuilder ServesImportedDocuments<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        return builder.WithMetadata(ServesImportedDocumentsMetadata.Instance);
    }
}
