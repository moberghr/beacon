using System.Net;
using Beacon.Core.Models;

namespace Beacon.Core.KnowledgeSources;

/// <summary>
/// A Confluence Cloud account's e-mail and API token, sent as basic authentication on every request. Its text form names
/// neither value, so a record printed by mistake leaks nothing.
/// </summary>
internal sealed record ConfluenceCredentials(string Email, string ApiToken)
{
    public override string ToString() => "ConfluenceCredentials { Email = ***, ApiToken = *** }";
}

/// <summary>
/// Which pages of a site a knowledge source imports: the pages of these spaces (keys), carrying any of
/// <see cref="Labels"/> when set, and only <see cref="RootPageId"/> and the pages below it when set.
/// </summary>
public sealed record ConfluenceScope(IReadOnlyList<string> SpaceKeys, IReadOnlyList<string> Labels, string? RootPageId)
{
    /// <summary>The scope as a knowledge source stores it: comma-separated space keys and labels, an optional root page id.</summary>
    public static ConfluenceScope FromStored(string? spaceKeys, string? labelFilter, string? rootPageId)
    {
        return new ConfluenceScope(
            SplitList(spaceKeys),
            SplitList(labelFilter),
            string.IsNullOrWhiteSpace(rootPageId) ? null : rootPageId.Trim());
    }

    private static List<string> SplitList(string? value)
    {
        return (value ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>
/// Whether a page may be imported, as the client could tell from its own and its ancestors' read restrictions. Confluence
/// Cloud needs permission to view a content to read its restrictions, and answers 404 for a content that is missing or
/// that the account cannot see.
/// </summary>
public enum ConfluencePageAccess
{
    /// <summary>Neither the page nor any ancestor has a read restriction.</summary>
    Readable = 0,

    /// <summary>
    /// The page or an ancestor names users or groups in its read restriction, or the site refused the account that
    /// content's restrictions (403): never imported, and its stored document is archived.
    /// </summary>
    Restricted = 1,

    /// <summary>
    /// A restriction could not be told: a lookup answered 404 or an answer that does not say, or an ancestor came without
    /// a usable id. Not imported in this run, but a stored document is not archived because of it.
    /// </summary>
    Unverified = 2,
}

/// <summary>Why a paged listing stopped: only <see cref="Complete"/> read it to its last page.</summary>
internal enum ConfluenceListingStop
{
    Complete = 0,

    /// <summary>The page budget was reached with more to come: a normal partial, the next sync continues.</summary>
    BudgetReached = 1,

    /// <summary>The site's next link left the site or the listing's endpoint.</summary>
    NextLinkRefused = 2,

    /// <summary>The site's next link repeated an earlier one.</summary>
    NextLinkRepeated = 3,

    /// <summary>The site answered a page with no results and a next link.</summary>
    EmptyPageWithNextLink = 4,
}

/// <summary>The stable codes of <see cref="ConfluenceListingStop"/>, for logs and security events.</summary>
internal static class ConfluenceListingStops
{
    public const string Complete = "complete";

    public const string BudgetReached = "budget_reached";

    public const string NextLinkRefused = "next_link_refused";

    public const string NextLinkRepeated = "next_link_repeated";

    public const string EmptyPageWithNextLink = "empty_page_with_next_link";

    public static string CodeOf(ConfluenceListingStop stop) => stop switch
    {
        ConfluenceListingStop.Complete => Complete,
        ConfluenceListingStop.BudgetReached => BudgetReached,
        ConfluenceListingStop.NextLinkRefused => NextLinkRefused,
        ConfluenceListingStop.NextLinkRepeated => NextLinkRepeated,
        _ => EmptyPageWithNextLink,
    };
}

/// <summary>
/// One Confluence page as the client read it, with its <see cref="Access"/>. Only a <see cref="ConfluencePageAccess.Readable"/>
/// page carries its <see cref="StorageBody"/>; any other's is empty, so its text never leaves the client. Its text form
/// names only the id, version and access, never the title or body.
/// </summary>
internal sealed record ConfluencePage(
    string Id,
    string Title,
    string SpaceKey,
    int Version,
    DateTime LastModifiedUtc,
    string StorageBody,
    IReadOnlyList<string> AncestorTitles,
    IReadOnlyList<string> Labels,
    string WebUrl,
    ConfluencePageAccess Access)
{
    public bool IsReadable => Access == ConfluencePageAccess.Readable;

    public bool IsRestricted => Access == ConfluencePageAccess.Restricted;

    public override string ToString() => $"ConfluencePage {{ Id = {Id}, Version = {Version}, Access = {Access} }}";
}

/// <summary>
/// Pages read from a listing, in the listing's order (the changed pages: oldest change first), and why it stopped
/// (<see cref="IsComplete"/> only when it read the last page). <see cref="OversizedPages"/> counts the pages left out
/// because even alone their answer exceeded the client's response size cap.
/// </summary>
internal sealed record ConfluencePageListing(IReadOnlyList<ConfluencePage> Pages, ConfluenceListingStop Stop)
{
    public bool IsComplete => Stop == ConfluenceListingStop.Complete;

    public int OversizedPages { get; init; }
}

/// <summary>A page's id and its <see cref="ConfluencePageAccess"/>, as the full pass lists them.</summary>
internal sealed record ConfluencePageRef(string Id, ConfluencePageAccess Access);

/// <summary>
/// Every page of a scope by id. Only a listing with <see cref="IsComplete"/> true may be used to archive the documents
/// whose page is gone: an incomplete one (<see cref="Stop"/> says why) archives nothing.
/// </summary>
internal sealed record ConfluencePageIdListing(IReadOnlyList<ConfluencePageRef> Pages, ConfluenceListingStop Stop)
{
    public bool IsComplete => Stop == ConfluenceListingStop.Complete;
}

/// <summary>
/// The restriction verdicts one sync has read, by content id, shared by its listings so an ancestor is looked up once per
/// sync. Holds ids and verdicts only.
/// </summary>
internal sealed class ConfluenceRestrictionCache
{
    private readonly Dictionary<string, ConfluencePageAccess> _verdicts = new(StringComparer.Ordinal);

    public int Count => _verdicts.Count;

    public bool TryGet(string id, out ConfluencePageAccess access) => _verdicts.TryGetValue(id, out access);

    public void Set(string id, ConfluencePageAccess access) => _verdicts[id] = access;
}

/// <summary>What a connection test found.</summary>
public enum ConfluenceConnectionStatus
{
    Ok = 0,
    Unauthorized = 1,
    Forbidden = 2,
    NotFound = 3,
    Unreachable = 4,
    UnexpectedResponse = 5,
}

/// <summary>A connection test's outcome and the HTTP status the site answered with, when it answered.</summary>
internal sealed record ConfluenceConnectionTestResult(ConfluenceConnectionStatus Status, int? HttpStatusCode)
{
    public bool IsOk => Status == ConfluenceConnectionStatus.Ok;
}

/// <summary>Why a Confluence call failed.</summary>
internal enum ConfluenceFailureKind
{
    /// <summary>The site answered with a status that is not a success (<see cref="ConfluenceRequestException.StatusCode"/>).</summary>
    HttpStatus = 0,

    /// <summary>The site could not be reached (name resolution, connection, TLS).</summary>
    Unreachable = 1,

    /// <summary>The site did not answer within the client's timeout.</summary>
    TimedOut = 2,

    /// <summary>
    /// The answer could not be read: larger than the client's cap or too slow to arrive. A listing of page bodies reads
    /// the same page again at half the page size before it gives up.
    /// </summary>
    Unreadable = 3,

    /// <summary>The answer was not the JSON the call expects.</summary>
    Malformed = 4,
}

/// <summary>
/// A Confluence call that failed. The message is Beacon's fixed wording plus, for <see cref="ConfluenceFailureKind.HttpStatus"/>,
/// the HTTP status code: never the URL, site, space, page, response body or a credential. A status failure wraps an
/// <see cref="HttpRequestException"/> carrying only the status, so failure logs name the code. HTTP 400 with the message.
/// </summary>
internal sealed class ConfluenceRequestException : BeaconException
{
    private ConfluenceRequestException(string message, ConfluenceFailureKind kind)
        : base(message)
    {
        Kind = kind;
    }

    private ConfluenceRequestException(string message, int statusCode, Exception inner)
        : base(message, inner)
    {
        Kind = ConfluenceFailureKind.HttpStatus;
        StatusCode = statusCode;
    }

    public ConfluenceFailureKind Kind { get; }

    public int? StatusCode { get; }

    internal static ConfluenceRequestException ForStatus(HttpStatusCode status)
    {
        var code = (int)status;
        var hint = status switch
        {
            HttpStatusCode.Unauthorized => " Check the account e-mail and API token.",
            HttpStatusCode.Forbidden => " The account may not read this site or space.",
            HttpStatusCode.NotFound => " Check the site URL, space keys and root page.",
            HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable => " The site is limiting requests; try again later.",
            _ => string.Empty,
        };

        return new ConfluenceRequestException(
            $"The Confluence site answered with HTTP {code}.{hint}",
            code,
            new HttpRequestException("The Confluence site answered with an error status.", null, status));
    }

    internal static ConfluenceRequestException Unreachable() =>
        new("The Confluence site could not be reached.", ConfluenceFailureKind.Unreachable);

    internal static ConfluenceRequestException TimedOut() =>
        new("The Confluence site did not answer in time.", ConfluenceFailureKind.TimedOut);

    internal static ConfluenceRequestException Unreadable() =>
        new("The Confluence site's answer could not be read: it was too large or too slow.", ConfluenceFailureKind.Unreadable);

    internal static ConfluenceRequestException Malformed() =>
        new("The Confluence site's answer was not in the expected form.", ConfluenceFailureKind.Malformed);
}
