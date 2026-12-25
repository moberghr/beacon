using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Beacon.Api.Middleware;

/// <summary>
/// The request's method and path as they are written to a log: one line, no control characters, bounded length.
/// A request that matched a route is written as the route's pattern, never with its values: a segment can be text the
/// caller wrote (a pushed document's path, §1.11). A request that matched none (a route that is not mapped, an id that is
/// not a number) is written up to its third segment, <c>/beacon/api/projects/...</c>: decoded, so it can carry line breaks
/// the caller chose.
/// </summary>
internal static class RequestLogText
{
    internal const int MaxLength = 256;

    private const int UnmatchedSegments = 3;

    public static string Method(HttpRequest request)
    {
        return OneLine(request.Method);
    }

    public static string Path(HttpRequest request)
    {
        var pattern = (request.HttpContext.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;

        return OneLine(pattern == null ? FirstSegments(request.Path.Value) : "/" + pattern.TrimStart('/'));
    }

    private static string? FirstSegments(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        var end = 0;
        for (var i = 0; i < UnmatchedSegments; i++)
        {
            end = path.IndexOf('/', end + 1);
            if (end < 0)
            {
                return path;
            }
        }

        return end == path.Length - 1 ? path : path[..end] + "/...";
    }

    internal static string OneLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var singleLine = text
            .Replace("\r", " ")
            .Replace("\n", " ");
        var length = Math.Min(singleLine.Length, MaxLength);
        var builder = new StringBuilder(length);

        for (var i = 0; i < length; i++)
        {
            var character = singleLine[i];
            builder.Append(IsLineOrControl(character) ? ' ' : character);
        }

        return builder.ToString();
    }

    // Control and format characters, and the Unicode line and paragraph separators some log viewers break lines on.
    private static bool IsLineOrControl(char character)
    {
        return char.IsControl(character) || character == (char)0x85 || character == (char)0x2028 || character == (char)0x2029;
    }
}
