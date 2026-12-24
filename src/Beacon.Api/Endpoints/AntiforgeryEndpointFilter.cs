using Beacon.Api.Authentication;
using Beacon.Api.Middleware;
using Beacon.Core.Helpers;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Beacon.Api.Endpoints;

/// <summary>
/// Validates the antiforgery token for non-GET/HEAD/OPTIONS requests from
/// authenticated users, and from anonymous callers too on an endpoint that carries
/// <see cref="AntiforgeryForAnonymousCallers"/>. Anonymous endpoints opt out via <c>.DisableAntiforgery()</c>.
/// Requests authenticated from their Authorization header (<see cref="HeaderAuthenticatedRequest"/>) are not validated.
/// </summary>
internal sealed class AntiforgeryEndpointFilter(
    IAntiforgery antiforgery,
    IOptions<AntiforgeryOptions> antiforgeryOptions,
    ILogger<AntiforgeryEndpointFilter> logger) : IEndpointFilter
{
    /// <summary>
    /// The header the React shell sends the token in (<c>web/src/lib/csrf.ts</c>). Antiforgery options are
    /// host-global, so a host that keeps the default <c>RequestVerificationToken</c> (for its own MVC/AJAX)
    /// would otherwise reject every SPA mutation.
    /// </summary>
    internal const string SpaHeaderName = "X-XSRF-TOKEN";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var method = httpContext.Request.Method;

        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return await next(context);
        }

        if (httpContext.User.Identity?.IsAuthenticated != true && !ValidatesAnonymousCallers(httpContext))
        {
            return await next(context);
        }

        // An API key or bearer token in the Authorization header is not sent by a browser on its own, so the request
        // cannot be forged; such callers get no antiforgery token either (GET /csrf).
        if (HeaderAuthenticatedRequest.Is(httpContext))
        {
            return await next(context);
        }

        CopySpaHeaderToConfiguredHeader(httpContext.Request);

        // Without the header, or on a host that names none, the framework would look for the token in the form, and read the
        // whole body for it, an uploaded file included. Beacon's clients send the header only.
        var headerName = antiforgeryOptions.Value.HeaderName;
        if (httpContext.Request.HasFormContentType && (headerName == null || !httpContext.Request.Headers.ContainsKey(headerName)))
        {
            return Refused(
                httpContext,
                "no token header",
                headerName == null
                    ? "The host's antiforgery options name no header, and Beacon takes the token from a header only."
                    : $"The required antiforgery header value \"{headerName}\" is not present.");
        }

        try
        {
            await antiforgery.ValidateRequestAsync(httpContext);
        }
        catch (AntiforgeryValidationException ex)
        {
            return Refused(httpContext, FailureCodes.Describe(ex), ex.Message);
        }

        return await next(context);
    }

    private IResult Refused(HttpContext httpContext, string failure, string detail)
    {
        logger.LogWarning("Antiforgery validation failed for {Method} {Path} ({Failure})", RequestLogText.Method(httpContext.Request), RequestLogText.Path(httpContext.Request), failure);

        return Results.Problem(
            title: "Invalid antiforgery token.",
            detail: detail,
            statusCode: StatusCodes.Status400BadRequest);
    }

    private static bool ValidatesAnonymousCallers(HttpContext httpContext)
    {
        return httpContext.GetEndpoint()?.Metadata.GetMetadata<AntiforgeryForAnonymousCallers>() != null;
    }

    // Only the header NAME is bridged; the token itself is still validated against the host's
    // antiforgery cookie and the caller's identity, so this does not weaken the check.
    private void CopySpaHeaderToConfiguredHeader(HttpRequest request)
    {
        var headerName = antiforgeryOptions.Value.HeaderName;
        if (headerName == null || string.Equals(headerName, SpaHeaderName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (request.Headers.ContainsKey(headerName) || !request.Headers.TryGetValue(SpaHeaderName, out var token))
        {
            return;
        }

        request.Headers[headerName] = token;
    }
}

/// <summary>
/// Endpoint metadata: <see cref="AntiforgeryEndpointFilter"/> validates the token on this endpoint even when the caller
/// is anonymous. For an anonymous endpoint whose answer changes browser state without a session, such as sign-out,
/// which emits cookie deletions: the session cookie is withheld from a cross-site request, so "anonymous" says nothing
/// about where the request came from.
/// </summary>
internal sealed class AntiforgeryForAnonymousCallers
{
    public static readonly AntiforgeryForAnonymousCallers Instance = new();
}
