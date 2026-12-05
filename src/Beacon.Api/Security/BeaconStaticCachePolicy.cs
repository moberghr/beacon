using System.Text.RegularExpressions;
using Beacon.Api.Authentication;
using Beacon.Core.Configuration;
using Microsoft.Net.Http.Headers;

namespace Beacon.Api.Security;

/// <summary>
/// The cache policy of the shipped SPA, set by <see cref="SecurityHeadersMiddleware"/> when a response starts: a file under
/// <c>/beacon/assets/</c> whose name carries a content hash is immutable, and the SPA's HTML document is revalidated on
/// every use, so a deployment never leaves a browser with an index that names chunks that no longer exist. A response that
/// already has a <c>Cache-Control</c> header, any status but 200, 206 (assets only) or 304 (a revalidation carries the policy too, so a copy cached before this header existed picks it up), and every other path are left alone.
/// </summary>
internal static partial class BeaconStaticCachePolicy
{
    internal const string ImmutableAsset = "public, max-age=31536000, immutable";
    internal const string RevalidatePage = "no-cache, private";

    private static readonly PathString AssetsPath = new("/beacon/assets");

    // Vite names every file under assets/ "[name]-[hash].[ext]": a hash of exactly eight base64url characters, taken as a
    // hash only when it holds a digit, an upper-case letter or an underscore, so a plain word such as "document" is not one.
    [GeneratedRegex(@"-(?=[A-Za-z0-9_-]{0,7}[0-9A-Z_])[A-Za-z0-9_-]{8}\.[A-Za-z0-9]+(\.map)?$", RegexOptions.None, matchTimeoutMilliseconds: 100)]
    private static partial Regex HashedFileName();

    internal enum Kind
    {
        None,
        Asset,
        Page
    }

    /// <summary>
    /// What the request could be: only a GET or HEAD under <c>/beacon</c>, never its API, MCP or embed routes. The response's
    /// status and content type decide the rest.
    /// </summary>
    internal static Kind Classify(HttpContext context)
    {
        var request = context.Request;
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
        {
            return Kind.None;
        }

        var path = request.Path;
        if (!path.StartsWithSegments(AuthenticationPathOptions.BeaconPath, StringComparison.OrdinalIgnoreCase)
            || BeaconEmbedPaths.RouteOf(path) != EmbedRoute.None
            || path.StartsWithSegments("/beacon/api", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/beacon/mcp", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/beacon/embed", StringComparison.OrdinalIgnoreCase))
        {
            return Kind.None;
        }

        if (path.StartsWithSegments(AssetsPath, StringComparison.OrdinalIgnoreCase, out var remaining))
        {
            var file = remaining.Value?.Trim('/') ?? string.Empty;

            return file.Length > 0 && !file.Contains('/') && HashedFileName().IsMatch(file)
                ? Kind.Asset
                : Kind.None;
        }

        return Kind.Page;
    }

    internal static void Apply(IHeaderDictionary headers, int statusCode, Kind kind)
    {
        if (kind == Kind.None || headers.ContainsKey(HeaderNames.CacheControl))
        {
            return;
        }

        if (kind == Kind.Asset)
        {
            if (statusCode is StatusCodes.Status200OK or StatusCodes.Status206PartialContent or StatusCodes.Status304NotModified)
            {
                headers.CacheControl = ImmutableAsset;
            }

            return;
        }

        if (statusCode is StatusCodes.Status200OK or StatusCodes.Status304NotModified
            && headers.ContentType.ToString().StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
        {
            headers.CacheControl = RevalidatePage;
        }
    }
}
