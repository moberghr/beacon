using System.Security.Cryptography;
using System.Text;
using Beacon.Core.Data.Entities.Projects;

namespace Beacon.Core.KnowledgeSources.Websites;

/// <summary>
/// The addresses a website source may request and the document paths their pages are stored under. Every address a site
/// names (a link, a sitemap entry, a redirect) becomes a request only through <see cref="Resolve"/>, which keeps it on the
/// source's own host.
/// </summary>
internal static class WebsiteAddress
{
    /// <summary>The longest address requested: what a document's link column holds.</summary>
    internal const int MaxLength = ProjectImportedDocument.MaxSourceUrlLength;

    // How much of an address too long for the path column stays readable before its hash.
    private const int KeptPathLength = ProjectImportedDocument.MaxPathLength - 65;

    private static readonly string[] PageExtensions = [".html", ".htm", ".xhtml", ".php", ".asp", ".aspx", ".jsp"];

    private static readonly HashSet<string> FileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".7z", ".avi", ".bmp", ".css", ".csv", ".dmg", ".doc", ".docx", ".eot", ".epub", ".exe", ".gif", ".gz", ".ico",
        ".jar", ".jpeg", ".jpg", ".js", ".json", ".m4a", ".mov", ".mp3", ".mp4", ".mpg", ".msi", ".ogg", ".otf", ".pdf",
        ".pkg", ".png", ".ppt", ".pptx", ".rar", ".rss", ".svg", ".tar", ".tgz", ".tif", ".tiff", ".ttf", ".wav",
        ".webm", ".webp", ".woff", ".woff2", ".xls", ".xlsx", ".xml", ".zip"
    };

    /// <summary>
    /// <paramref name="reference"/> as an address to request, resolved against <paramref name="page"/>: https on the default
    /// port (an http link to the same host is requested over https), on exactly the page's host, without user info, its
    /// fragment dropped, at most <see cref="MaxLength"/> characters. Null for anything else.
    /// </summary>
    public static Uri? Resolve(Uri page, string? reference)
    {
        var text = reference?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength || !Uri.TryCreate(page, text, out var uri))
        {
            return null;
        }

        if ((uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !IsSameHost(uri, page))
        {
            return null;
        }

        var address = $"https://{page.IdnHost}{uri.PathAndQuery}";

        return address.Length <= MaxLength && Uri.TryCreate(address, UriKind.Absolute, out var resolved) ? resolved : null;
    }

    /// <summary>
    /// The path a page is stored under: its host, path (without a trailing slash) and query. One too long for the column
    /// keeps its start and ends in the SHA-256 of the whole.
    /// </summary>
    public static string PathOf(Uri uri)
    {
        var path = uri.IdnHost + uri.AbsolutePath.TrimEnd('/') + uri.Query;

        return path.Length <= ProjectImportedDocument.MaxPathLength
            ? path
            : $"{path[..KeptPathLength]}~{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))}";
    }

    /// <summary>
    /// Whether <paramref name="uri"/> is the start address or below it: below its folder when the start address names a page
    /// file (<c>/docs/index.html</c> covers <c>/docs/</c>). A start address without a path covers the whole host.
    /// </summary>
    public static bool IsBelow(Uri start, Uri uri)
    {
        if (!string.Equals(start.IdnHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var path = start.AbsolutePath;
        var folder = path;
        if (!path.EndsWith('/'))
        {
            folder = PageExtensions.Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase))
                ? path[..(path.LastIndexOf('/') + 1)]
                : path + "/";
        }

        return uri.AbsolutePath.StartsWith(folder, StringComparison.Ordinal)
            || uri.AbsolutePath == path
            || uri.AbsolutePath == folder.TrimEnd('/');
    }

    /// <summary>Whether the address names a file that is no page (an image, an archive, a PDF), so it is not requested.</summary>
    public static bool IsFile(Uri uri) => FileExtensions.Contains(Path.GetExtension(uri.AbsolutePath));

    // A host that is no valid internationalized name parses, and throws only when its ASCII form is asked for.
    private static bool IsSameHost(Uri uri, Uri page)
    {
        try
        {
            return string.Equals(uri.IdnHost, page.IdnHost, StringComparison.OrdinalIgnoreCase);
        }
        catch (UriFormatException)
        {
            return false;
        }
    }
}
