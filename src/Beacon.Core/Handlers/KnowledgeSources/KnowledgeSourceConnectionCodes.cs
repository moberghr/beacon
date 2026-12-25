using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Websites;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>What a knowledge source's connection test answers (<see cref="TestKnowledgeSourceResult.Status"/>): codes, never a value.</summary>
public static class KnowledgeSourceConnectionCodes
{
    public const string Ok = "ok";

    /// <summary>The site refused the credentials.</summary>
    public const string Unauthorized = "unauthorized";

    /// <summary>The account may not read what was asked.</summary>
    public const string Forbidden = "forbidden";

    /// <summary>A space (or the site's API) was not found.</summary>
    public const string NotFound = "not_found";

    /// <summary>The site could not be reached or did not answer in time.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>The site answered with something that is not Confluence's answer, or not a page or sitemap.</summary>
    public const string UnexpectedResponse = "unexpected_response";

    /// <summary>The website gets too many requests, or is not available for now.</summary>
    public const string RateLimited = "rate_limited";

    /// <summary>The website redirects to an address the source does not cover, often another host.</summary>
    public const string Redirected = "redirected";

    /// <summary>The website's robots.txt does not let Beacon read this address.</summary>
    public const string RobotsDisallowed = "robots_disallowed";

    /// <summary>The website's robots.txt could not be read, so a sync would read nothing.</summary>
    public const string RobotsUnreadable = "robots_unreadable";

    /// <summary>The sitemap lists no page on its own host.</summary>
    public const string NoPages = "no_pages";

    /// <summary>The page has no text without JavaScript.</summary>
    public const string NoText = "no_text";

    /// <summary>The stored credentials could not be read; nothing was sent.</summary>
    public const string CredentialsUnreadable = KnowledgeSourceSyncCodes.CredentialsUnreadable;

    public static string Of(ConfluenceConnectionStatus status) => status switch
    {
        ConfluenceConnectionStatus.Ok => Ok,
        ConfluenceConnectionStatus.Unauthorized => Unauthorized,
        ConfluenceConnectionStatus.Forbidden => Forbidden,
        ConfluenceConnectionStatus.NotFound => NotFound,
        ConfluenceConnectionStatus.Unreachable => Unreachable,
        _ => UnexpectedResponse
    };

    internal static string Of(WebsiteRequestException failure) => failure.Kind switch
    {
        WebsiteFailureKind.Unreachable or WebsiteFailureKind.TimedOut => Unreachable,
        WebsiteFailureKind.Moved => Redirected,
        WebsiteFailureKind.RobotsDisallowed => RobotsDisallowed,
        WebsiteFailureKind.RobotsUnreadable => RobotsUnreadable,
        WebsiteFailureKind.NoPages => NoPages,
        WebsiteFailureKind.NoText => NoText,
        _ => failure.StatusCode switch
        {
            401 => Unauthorized,
            403 => Forbidden,
            404 or 410 => NotFound,
            429 or 503 => RateLimited,
            _ => UnexpectedResponse
        }
    };
}
