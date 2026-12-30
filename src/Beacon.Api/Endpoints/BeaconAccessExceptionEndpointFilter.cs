using System.Globalization;
using Beacon.Core.Models;

namespace Beacon.Api.Endpoints;

/// <summary>
/// Maps the access outcomes Beacon's handlers throw to RFC 7807 responses on every <c>/beacon/api</c> endpoint, whatever
/// exception handling the host adds: <see cref="BeaconForbiddenException"/> → 403 and
/// <see cref="BeaconNotFoundException"/> → 404, both without the exception's message (a caller cannot tell a resource it
/// may not see from a missing one); <see cref="BeaconConflictException"/> → 409 and
/// <see cref="BeaconRateLimitedException"/> → 429 and <see cref="BeaconValidationException"/> → 400 with theirs, and the refusal's <c>code</c> when it has one. Only these Beacon exceptions: any other exception (an
/// <see cref="UnauthorizedAccessException"/> from file access, say) is left to the host's exception handling. Each
/// mapping is logged with the exception type, the route name and the route's ids (its int-constrained values) only. The outermost filter of the
/// group, so it also covers the filters after it.
/// </summary>
internal sealed class BeaconAccessExceptionEndpointFilter(ILogger<BeaconAccessExceptionEndpointFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (BeaconForbiddenException ex)
        {
            return Mapped(context, ex, StatusCodes.Status403Forbidden, "Forbidden");
        }
        catch (BeaconNotFoundException ex)
        {
            return Mapped(context, ex, StatusCodes.Status404NotFound, "Not Found");
        }
        catch (BeaconValidationException ex)
        {
            return Mapped(context, ex, StatusCodes.Status400BadRequest, ex.Message, ex.Code);
        }
        catch (BeaconConflictException ex)
        {
            return Mapped(context, ex, StatusCodes.Status409Conflict, ex.Message, ex.Code);
        }
        catch (BeaconRateLimitedException ex)
        {
            return Mapped(context, ex, StatusCodes.Status429TooManyRequests, ex.Message);
        }
    }

    private IResult Mapped(EndpointFilterInvocationContext context, Exception exception, int statusCode, string title, string? code = null)
    {
        var httpContext = context.HttpContext;
        var endpoint = httpContext.GetEndpoint();
        var routeName = endpoint?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;
        var routePattern = (endpoint as RouteEndpoint)?.RoutePattern;
        // Only a value the route itself constrains to an int is an id; any other may be text the caller wrote, digits or not.
        var routeIds = httpContext.Request.RouteValues
            .Where(x => routePattern?.GetParameter(x.Key)?.ParameterPolicies.Any(y => y.Content == "int") == true)
            .Where(x => int.TryParse(x.Value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .Select(x => $"{x.Key}={x.Value}")
            .ToList();

        logger.LogInformation(
            "Mapped {ExceptionType} to HTTP {StatusCode} on route {RouteName} ({RouteIds})",
            exception.GetType().Name,
            statusCode,
            routeName ?? "unnamed",
            string.Join(",", routeIds));

        return Results.Problem(
            title: title,
            statusCode: statusCode,
            extensions: code == null ? null : new Dictionary<string, object?> { ["code"] = code });
    }
}
