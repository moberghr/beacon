using Microsoft.AspNetCore.Http;

namespace Beacon.Api.Telemetry;

/// <summary>
/// Identifies requests to the push API's document routes, whatever their method. Their URL holds the document's path, text
/// the caller wrote, so a host that traces incoming HTTP should leave them out, for example with OpenTelemetry's
/// <c>AddAspNetCoreInstrumentation(x =&gt; x.Filter = y =&gt; !PushedDocumentRequests.IsPushedDocumentRequest(y.Request))</c>.
/// Such a request then has no HTTP span of its own.
/// </summary>
public static class PushedDocumentRequests
{
    // Judged by the path alone: a tracing filter runs before routing.
    public static bool IsPushedDocumentRequest(HttpRequest request)
    {
        if (!request.Path.StartsWithSegments("/beacon/api/projects", out var rest))
        {
            return false;
        }

        // "/{projectId}/documents/…"
        var segments = (rest.Value ?? string.Empty).Split('/', 4);

        return segments.Length == 4 && segments[2].Equals("documents", StringComparison.OrdinalIgnoreCase);
    }
}
