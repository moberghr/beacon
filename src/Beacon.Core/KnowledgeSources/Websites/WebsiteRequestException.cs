using System.Net;
using Beacon.Core.Models;

namespace Beacon.Core.KnowledgeSources.Websites;

/// <summary>Why a website could not be read.</summary>
internal enum WebsiteFailureKind
{
    /// <summary>The site answered with a status that is not a success (<see cref="WebsiteRequestException.StatusCode"/>).</summary>
    HttpStatus = 0,

    /// <summary>The site could not be reached (name resolution, connection, TLS).</summary>
    Unreachable = 1,

    /// <summary>The site did not answer within the client's timeout.</summary>
    TimedOut = 2,

    /// <summary>The answer was larger than the client's cap or too slow to arrive.</summary>
    Unreadable = 3,

    /// <summary>The answer was not a page or a sitemap.</summary>
    Malformed = 4,

    /// <summary>
    /// The site redirects to an address the source does not cover: another host, outside the start address, or one
    /// robots.txt disallows.
    /// </summary>
    Moved = 5,

    /// <summary>The site's robots.txt disallows the source's own address.</summary>
    RobotsDisallowed = 6,

    /// <summary>The site's robots.txt could not be read, so nothing else is.</summary>
    RobotsUnreadable = 7,

    /// <summary>No page had any text: often a site that needs JavaScript to show its pages.</summary>
    NoText = 8,

    /// <summary>The sitemap lists no page on its own host.</summary>
    NoPages = 9
}

/// <summary>
/// A website read that failed. The message is Beacon's fixed wording plus, for <see cref="WebsiteFailureKind.HttpStatus"/>,
/// the status code: never the address, host or anything the site answered. HTTP 400 with the message.
/// </summary>
internal sealed class WebsiteRequestException : BeaconException
{
    private WebsiteRequestException(string message, WebsiteFailureKind kind)
        : base(message)
    {
        Kind = kind;
    }

    private WebsiteRequestException(string message, HttpStatusCode status)
        : base(message, new HttpRequestException("The website answered with an error status.", null, status))
    {
        Kind = WebsiteFailureKind.HttpStatus;
        StatusCode = (int)status;
    }

    public WebsiteFailureKind Kind { get; }

    public int? StatusCode { get; }

    internal static WebsiteRequestException ForStatus(HttpStatusCode status) =>
        new($"The website answered with HTTP {(int)status}.", status);

    internal static WebsiteRequestException Unreachable() =>
        new("The website could not be reached.", WebsiteFailureKind.Unreachable);

    internal static WebsiteRequestException TimedOut() =>
        new("The website did not answer in time.", WebsiteFailureKind.TimedOut);

    internal static WebsiteRequestException Unreadable() =>
        new("The website's answer could not be read: it was too large or too slow.", WebsiteFailureKind.Unreadable);

    internal static WebsiteRequestException Malformed() =>
        new("The website's answer was not a page or a sitemap.", WebsiteFailureKind.Malformed);

    internal static WebsiteRequestException Moved() =>
        new("The website redirects to an address this source does not cover.", WebsiteFailureKind.Moved);

    internal static WebsiteRequestException RobotsDisallowed() =>
        new("The website's robots.txt does not allow Beacon to read this address.", WebsiteFailureKind.RobotsDisallowed);

    internal static WebsiteRequestException RobotsUnreadable() =>
        new("The website's robots.txt could not be read, so nothing else was.", WebsiteFailureKind.RobotsUnreadable);

    internal static WebsiteRequestException NoText() =>
        new("No page of the website had any text to import.", WebsiteFailureKind.NoText);

    internal static WebsiteRequestException NoPages() =>
        new("The sitemap lists no page on its own host.", WebsiteFailureKind.NoPages);
}
