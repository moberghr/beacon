using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Beacon.Core.Configuration;
using Beacon.Core.Http;
using Microsoft.Extensions.Options;

namespace Beacon.Core.KnowledgeSources;

/// <summary>
/// Reads pages from a Confluence Cloud site through the <see cref="BeaconHttpClients.Confluence"/> client. Every call
/// first passes the site URL through <see cref="IKnowledgeSourceHostPolicy"/> and builds its request URIs only from the
/// host that policy returns (the site base is <c>https://{host}/wiki</c>). Space keys, labels and the root page id are
/// validated before they enter CQL (a refusal names the rule, never the value). Failures are
/// <see cref="ConfluenceRequestException"/>s with fixed wording and at most the HTTP status code; host refusals are
/// <see cref="KnowledgeSourceRefusedException"/>s. Logs nothing.
/// </summary>
internal interface IConfluenceClient
{
    /// <summary>
    /// The scope's pages changed since <paramref name="modifiedSinceUtc"/> (all pages when null), oldest change first,
    /// with their storage-format bodies, at most <c>Beacon:KnowledgeSources:MaxPagesPerSync</c> of them (pages left out as
    /// oversized count too). The window starts one day before the given time: CQL reads dates in the account's time zone,
    /// at minute precision. Restriction verdicts are read through and kept in <paramref name="restrictions"/>.
    /// </summary>
    Task<ConfluencePageListing> GetChangedPagesAsync(
        string siteUrl,
        ConfluenceCredentials credentials,
        ConfluenceScope scope,
        DateTime? modifiedSinceUtc,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken);

    /// <summary>Every page of the scope by id, with its access, for the full pass.</summary>
    Task<ConfluencePageIdListing> GetPageIdsAsync(
        string siteUrl,
        ConfluenceCredentials credentials,
        ConfluenceScope scope,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken);

    /// <summary>
    /// The pages of <paramref name="pageIds"/> (digits only) still in the scope, with their storage-format bodies and their
    /// access as <see cref="GetChangedPagesAsync"/> reads them, through the same search in batches of
    /// <see cref="ConfluenceClient.ChangedPagesPageSize"/> ids. A page the site no longer returns is not in the result.
    /// </summary>
    Task<ConfluencePageListing> GetPagesByIdAsync(
        string siteUrl,
        ConfluenceCredentials credentials,
        ConfluenceScope scope,
        IReadOnlyList<string> pageIds,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken);

    /// <summary>
    /// One authenticated call: the spaces when <paramref name="spaceKeys"/> names any (each must be found), else the
    /// current user. Answers a status code instead of throwing for anything the site answers or fails to answer.
    /// </summary>
    Task<ConfluenceConnectionTestResult> TestConnectionAsync(
        string siteUrl,
        ConfluenceCredentials credentials,
        IReadOnlyList<string> spaceKeys,
        CancellationToken cancellationToken);
}

internal sealed class ConfluenceClient(
    IHttpClientFactory httpClientFactory,
    IKnowledgeSourceHostPolicy hostPolicy,
    IOptions<KnowledgeSourceOptions> options,
    TimeProvider timeProvider) : IConfluenceClient
{
    internal const string SearchPath = "/wiki/rest/api/content/search";

    internal const string ChangedPagesExpand =
        "body.storage,version,ancestors,metadata.labels,restrictions.read.restrictions.user,restrictions.read.restrictions.group,space";

    internal const string PageIdsExpand = "ancestors,restrictions.read.restrictions.user,restrictions.read.restrictions.group";

    internal const int ChangedPagesPageSize = 50;

    internal const int PageIdsPageSize = 100;

    /// <summary>The most page ids one full-pass listing reads before it reports itself incomplete.</summary>
    internal const int MaxListedPageIds = KnowledgeSourceOptions.MaxAllowedPagesPerSync;

    /// <summary>The expansion of a page read again only to count it as oversized and pass it: no body.</summary>
    internal const string OversizedPageExpand = "version";

    /// <summary>Attempts per request, the first included; only 429 and 503 are tried again.</summary>
    internal const int MaxAttempts = 4;

    internal const int MaxJitterMilliseconds = 1000;

    internal const int MaxSpaceKeys = 50;

    internal const int MaxSpaceKeyLength = 255;

    internal const int MaxLabels = 20;

    internal const int MaxLabelLength = 255;

    internal const int MaxRootPageIdLength = 20;

    internal const string CredentialsMessage =
        "The account e-mail and API token are required; the e-mail may not contain a colon, and neither may hold control characters.";

    internal const string NoSpaceKeysMessage = "At least one space key is required.";

    internal const string TooManySpaceKeysMessage = "At most 50 space keys are allowed.";

    internal const string SpaceKeyMessage =
        "Each space key must be 1 to 255 characters long and hold only letters, digits and the characters _ ~ -.";

    internal const string TooManyLabelsMessage = "At most 20 labels are allowed.";

    internal const string LabelMessage = "Each label must be 1 to 255 characters long, without quotes, backslashes or control characters.";

    internal const string RootPageMessage = "The root page id must be 1 to 20 digits.";

    /// <summary>The longest wait a Retry-After may ask for; a longer one fails the call at once.</summary>
    internal static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(60);

    /// <summary>Subtracted from the since-time: CQL reads dates in the account's time zone.</summary>
    internal static readonly TimeSpan SincePad = TimeSpan.FromDays(1);

    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 64 };

    /// <summary>The most page ids <see cref="GetPageIdsAsync"/> reads: <see cref="MaxListedPageIds"/>, lower in tests.</summary>
    internal int PageIdBudget { get; init; } = MaxListedPageIds;

    public async Task<ConfluencePageListing> GetChangedPagesAsync(
        string siteUrl,
        ConfluenceCredentials credentials,
        ConfluenceScope scope,
        DateTime? modifiedSinceUtc,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken)
    {
        var site = SiteOf(siteUrl);
        EnsureCredentials(credentials);
        var cql = ChangedPagesCql(scope, modifiedSinceUtc);

        return await ReadPagesAsync(site, credentials, cql, options.Value.MaxPagesPerSync, restrictions, cancellationToken);
    }

    public async Task<ConfluencePageIdListing> GetPageIdsAsync(
        string siteUrl,
        ConfluenceCredentials credentials,
        ConfluenceScope scope,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken)
    {
        var site = SiteOf(siteUrl);
        EnsureCredentials(credentials);
        var cql = $"{ScopeCql(scope)} ORDER BY created ASC";
        var pages = new Dictionary<string, ConfluencePageRef>(StringComparer.Ordinal);

        var stop = await PageThroughAsync(
            new Listing(site, cql, PageIdsPageSize, PageIdsExpand, Shrinkable: false),
            credentials,
            PageIdBudget,
            () => pages.Count,
            async x =>
            {
                var id = IdOf(x) ?? throw ConfluenceRequestException.Malformed();
                var access = await AccessOfAsync(x, id, site, credentials, restrictions, cancellationToken);
                pages[id] = new ConfluencePageRef(id, access);
            },
            () => { },
            cancellationToken);

        return new ConfluencePageIdListing(pages.Values.ToList(), stop);
    }

    public async Task<ConfluencePageListing> GetPagesByIdAsync(
        string siteUrl,
        ConfluenceCredentials credentials,
        ConfluenceScope scope,
        IReadOnlyList<string> pageIds,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken)
    {
        var site = SiteOf(siteUrl);
        EnsureCredentials(credentials);
        if (!pageIds.All(IsPageId))
        {
            throw new ArgumentException("Page ids are digits only.", nameof(pageIds));
        }

        var scopeCql = ScopeCql(scope);
        var pages = new List<ConfluencePage>();
        var oversized = 0;
        var batches = pageIds
            .Distinct(StringComparer.Ordinal)
            .Chunk(ChangedPagesPageSize)
            .ToList();
        foreach (var batch in batches)
        {
            var cql = $"{scopeCql} AND id in ({string.Join(",", batch)})";
            var read = await ReadPagesAsync(site, credentials, cql, batch.Length, restrictions, cancellationToken);
            pages.AddRange(read.Pages);
            oversized += read.OversizedPages;
            if (!read.IsComplete)
            {
                return new ConfluencePageListing(pages, read.Stop) { OversizedPages = oversized };
            }
        }

        return new ConfluencePageListing(pages, ConfluenceListingStop.Complete) { OversizedPages = oversized };
    }

    public async Task<ConfluenceConnectionTestResult> TestConnectionAsync(
        string siteUrl,
        ConfluenceCredentials credentials,
        IReadOnlyList<string> spaceKeys,
        CancellationToken cancellationToken)
    {
        var site = SiteOf(siteUrl);
        EnsureCredentials(credentials);
        if (spaceKeys.Count > 0)
        {
            ValidateSpaceKeys(spaceKeys);
        }

        var uri = spaceKeys.Count == 0
            ? new Uri(site, "/wiki/rest/api/user/current")
            : new Uri(site, $"/wiki/rest/api/space?{string.Join("&", spaceKeys.Select(x => $"spaceKey={Uri.EscapeDataString(x)}"))}&limit={spaceKeys.Count}");

        try
        {
            using var response = await SendAsync(uri, credentials, cancellationToken);
            var status = (int)response.StatusCode;
            var refused = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => ConfluenceConnectionStatus.Unauthorized,
                HttpStatusCode.Forbidden => ConfluenceConnectionStatus.Forbidden,
                HttpStatusCode.NotFound => ConfluenceConnectionStatus.NotFound,
                _ => response.IsSuccessStatusCode ? (ConfluenceConnectionStatus?)null : ConfluenceConnectionStatus.UnexpectedResponse,
            };
            if (refused is { } code)
            {
                return new ConfluenceConnectionTestResult(code, status);
            }

            using var document = await ReadJsonAsync(response, cancellationToken);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ConfluenceConnectionTestResult(ConfluenceConnectionStatus.UnexpectedResponse, status);
            }

            if (spaceKeys.Count == 0)
            {
                // A site that admits anonymous reads answers the anonymous user when it did not accept the credentials.
                var anonymous = StringOf(root, "type") == "anonymous";

                return new ConfluenceConnectionTestResult(
                    anonymous ? ConfluenceConnectionStatus.Unauthorized : ConfluenceConnectionStatus.Ok,
                    status);
            }

            if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                return new ConfluenceConnectionTestResult(ConfluenceConnectionStatus.UnexpectedResponse, status);
            }

            var found = results
                .EnumerateArray()
                .Select(x => StringOf(x, "key"))
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return new ConfluenceConnectionTestResult(
                spaceKeys.All(x => found.Contains(x)) ? ConfluenceConnectionStatus.Ok : ConfluenceConnectionStatus.NotFound,
                status);
        }
        catch (ConfluenceRequestException ex) when (ex.Kind is ConfluenceFailureKind.Unreachable or ConfluenceFailureKind.TimedOut)
        {
            return new ConfluenceConnectionTestResult(ConfluenceConnectionStatus.Unreachable, null);
        }
        catch (ConfluenceRequestException ex)
        {
            return new ConfluenceConnectionTestResult(ConfluenceConnectionStatus.UnexpectedResponse, ex.StatusCode);
        }
    }

    /// <summary>
    /// The CQL of the changed-pages listing: the scope, then the window's start less <see cref="SincePad"/> at minute
    /// precision (none when <paramref name="modifiedSinceUtc"/> is null), oldest change first.
    /// </summary>
    internal static string ChangedPagesCql(ConfluenceScope scope, DateTime? modifiedSinceUtc)
    {
        var cql = new StringBuilder(ScopeCql(scope));
        if (modifiedSinceUtc is { } since)
        {
            var utc = since.Kind == DateTimeKind.Local ? since.ToUniversalTime() : since;
            if (utc - DateTime.MinValue > SincePad)
            {
                var start = (utc - SincePad).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                cql.Append($" AND lastmodified >= \"{start}\"");
            }
        }

        cql.Append(" ORDER BY lastmodified ASC");

        return cql.ToString();
    }

    /// <summary>The pages a scope covers, its values validated and quoted. The root page counts with the pages below it.</summary>
    internal static string ScopeCql(ConfluenceScope scope)
    {
        ValidateSpaceKeys(scope.SpaceKeys);

        var cql = new StringBuilder("type = page AND space in (");
        cql.Append(string.Join(",", scope.SpaceKeys.Select(Quote)));
        cql.Append(')');

        if (scope.Labels.Count > 0)
        {
            if (scope.Labels.Count > MaxLabels)
            {
                throw new KnowledgeSourceRefusedException(TooManyLabelsMessage);
            }

            if (!scope.Labels.All(IsLabel))
            {
                throw new KnowledgeSourceRefusedException(LabelMessage);
            }

            cql.Append(" AND label in (");
            cql.Append(string.Join(",", scope.Labels.Select(Quote)));
            cql.Append(')');
        }

        if (scope.RootPageId != null)
        {
            if (!IsPageId(scope.RootPageId))
            {
                throw new KnowledgeSourceRefusedException(RootPageMessage);
            }

            cql.Append($" AND (id = {scope.RootPageId} OR ancestor = {scope.RootPageId})");
        }

        return cql.ToString();
    }

    /// <summary>
    /// The site-relative or absolute next link a listing answered, as a URI to request: only on the site's own host
    /// (https, default port, no user part) and on <paramref name="path"/>, the path the listing started on; null for any
    /// other. A link that dropped the expansions gets them back, so a later page is never read without its body.
    /// </summary>
    internal static Uri? ResolveNext(Uri site, string link, string path, string expand)
    {
        if (string.IsNullOrWhiteSpace(link))
        {
            return null;
        }

        Uri? candidate;
        if (link.StartsWith('/') && !link.StartsWith("//", StringComparison.Ordinal))
        {
            // Confluence's v1 links are relative to the site base (https://{host}/wiki), v2 links to the host.
            var relative = link.StartsWith("/wiki/", StringComparison.Ordinal) ? link : $"/wiki{link}";
            Uri.TryCreate(site, relative, out candidate);
        }
        else
        {
            Uri.TryCreate(link, UriKind.Absolute, out candidate);
        }

        if (candidate == null
            || candidate.Scheme != Uri.UriSchemeHttps
            || !string.Equals(candidate.Host, site.Host, StringComparison.OrdinalIgnoreCase)
            || !candidate.IsDefaultPort
            || !string.IsNullOrEmpty(candidate.UserInfo)
            || !string.IsNullOrEmpty(candidate.Fragment)
            || candidate.AbsolutePath != path)
        {
            return null;
        }

        var hasExpand = candidate.Query
            .TrimStart('?')
            .Split('&')
            .Any(x => x.StartsWith("expand=", StringComparison.Ordinal));

        return hasExpand
            ? candidate
            : new Uri($"{candidate.AbsoluteUri}{(string.IsNullOrEmpty(candidate.Query) ? "?" : "&")}expand={expand}");
    }

    /// <summary>
    /// Whether a restrictions object (<c>{ user: {...}, group: {...} }</c>) names any user or group: null when it does not
    /// say (a collection missing or not expanded).
    /// </summary>
    internal static bool? ReadRestrictions(JsonElement restrictions)
    {
        if (restrictions.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var user = HasEntries(restrictions, "user");
        var group = HasEntries(restrictions, "group");
        if (user == true || group == true)
        {
            return true;
        }

        return user == false && group == false ? false : null;
    }

    /// <summary>
    /// <paramref name="uri"/> with its <c>limit</c> and <c>expand</c> parameters set to the given ones, every other
    /// parameter kept as it was: a next link can neither drop the expansions nor change the page size.
    /// </summary>
    internal static Uri WithPaging(Uri uri, int limit, string expand)
    {
        var kept = uri.Query
            .TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => !x.StartsWith("limit=", StringComparison.Ordinal))
            .Where(x => !x.StartsWith("expand=", StringComparison.Ordinal))
            .Append(string.Create(CultureInfo.InvariantCulture, $"limit={limit}"))
            .Append($"expand={expand}");

        return new Uri($"{uri.GetLeftPart(UriPartial.Path)}?{string.Join("&", kept)}");
    }

    /// <summary>
    /// How long to wait before a request the site turned away for now (429, 503) is tried again: what its Retry-After asks
    /// for, else a doubling back-off, plus jitter. Null when it asks for more than <see cref="MaxRetryWait"/>.
    /// </summary>
    internal static TimeSpan? RetryDelay(HttpResponseMessage response, int attempt, DateTimeOffset now)
    {
        var retryAfter = response.Headers.RetryAfter;
        TimeSpan wait;
        if (retryAfter?.Delta is { } delta)
        {
            wait = delta;
        }
        else if (retryAfter?.Date is { } date)
        {
            wait = date - now;
        }
        else
        {
            wait = TimeSpan.FromSeconds(1 << (attempt - 1));
        }

        if (wait > MaxRetryWait)
        {
            return null;
        }

        var floor = wait > TimeSpan.Zero ? wait : TimeSpan.Zero;

        return floor + TimeSpan.FromMilliseconds(Random.Shared.Next(0, MaxJitterMilliseconds));
    }

    private static Uri SearchUri(Uri site, string cql, int pageSize, string expand)
    {
        return new Uri(site, $"{SearchPath}?cql={Uri.EscapeDataString(cql)}&limit={pageSize}&expand={expand}");
    }

    // The changed pages, or a batch of pages by id: page bodies, so an answer over the size cap is read again smaller.
    private async Task<ConfluencePageListing> ReadPagesAsync(
        Uri site,
        ConfluenceCredentials credentials,
        string cql,
        int budget,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken)
    {
        var pages = new List<ConfluencePage>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var oversized = 0;

        var stop = await PageThroughAsync(
            new Listing(site, cql, ChangedPagesPageSize, ChangedPagesExpand, Shrinkable: true),
            credentials,
            budget,
            () => pages.Count + oversized,
            async x =>
            {
                var page = await ReadPageAsync(x, site, credentials, restrictions, cancellationToken);

                // A page changed while the listing was read comes again later: keep its newest copy, in its newest place.
                if (!ids.Add(page.Id))
                {
                    pages.RemoveAll(y => y.Id == page.Id);
                }

                pages.Add(page);
            },
            () => oversized++,
            cancellationToken);

        return new ConfluencePageListing(pages, stop) { OversizedPages = oversized };
    }

    // Reads a paged search listing from first to last page and says why it stopped. Every request after the first follows
    // the site's next link only on the site and the search path, with the listing's own page size and expansions. A
    // shrinkable listing (page bodies) whose answer cannot be read (over the size cap, or too slow) reads the same page
    // again at half the page size, down to one; a single page still unreadable is read once more without its body, only
    // to be counted (skip) and passed, and the listing goes on at its full page size.
    private async Task<ConfluenceListingStop> PageThroughAsync(
        Listing listing,
        ConfluenceCredentials credentials,
        int budget,
        Func<int> count,
        Func<JsonElement, Task> add,
        Action skip,
        CancellationToken cancellationToken)
    {
        var size = listing.PageSize;
        var next = SearchUri(listing.Site, listing.Cql, size, listing.Expand);
        var requested = new HashSet<string>(StringComparer.Ordinal) { next.AbsoluteUri };
        while (true)
        {
            JsonDocument document;
            var oversized = false;
            try
            {
                document = await GetJsonAsync(next, credentials, cancellationToken);
            }
            catch (ConfluenceRequestException ex) when (listing.Shrinkable && ex.Kind == ConfluenceFailureKind.Unreadable)
            {
                if (size > 1)
                {
                    size /= 2;
                    next = WithPaging(next, size, listing.Expand);
                    continue;
                }

                oversized = true;
                document = await GetJsonAsync(WithPaging(next, 1, OversizedPageExpand), credentials, cancellationToken);
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("results", out var results)
                    || results.ValueKind != JsonValueKind.Array)
                {
                    throw ConfluenceRequestException.Malformed();
                }

                foreach (var item in results.EnumerateArray())
                {
                    if (count() >= budget)
                    {
                        return ConfluenceListingStop.BudgetReached;
                    }

                    if (!oversized)
                    {
                        await add(item);
                        continue;
                    }

                    _ = IdOf(item) ?? throw ConfluenceRequestException.Malformed();
                    skip();
                }

                var link = NextLinkOf(root);
                if (link == null)
                {
                    return ConfluenceListingStop.Complete;
                }

                if (results.GetArrayLength() == 0)
                {
                    return ConfluenceListingStop.EmptyPageWithNextLink;
                }

                var resolved = ResolveNext(listing.Site, link, SearchPath, listing.Expand);
                if (resolved == null)
                {
                    return ConfluenceListingStop.NextLinkRefused;
                }

                size = oversized ? listing.PageSize : size;
                resolved = WithPaging(resolved, size, listing.Expand);
                if (!requested.Add(resolved.AbsoluteUri))
                {
                    return ConfluenceListingStop.NextLinkRepeated;
                }

                if (count() >= budget)
                {
                    return ConfluenceListingStop.BudgetReached;
                }

                next = resolved;
            }
        }
    }

    private async Task<ConfluencePage> ReadPageAsync(
        JsonElement item,
        Uri site,
        ConfluenceCredentials credentials,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken)
    {
        var id = IdOf(item) ?? throw ConfluenceRequestException.Malformed();
        var title = StringOf(item, "title") ?? throw ConfluenceRequestException.Malformed();

        // The expansions the listing asked for: without them the page cannot be told or imported correctly.
        if (!item.TryGetProperty("version", out var version)
            || version.ValueKind != JsonValueKind.Object
            || !version.TryGetProperty("number", out var number)
            || !number.TryGetInt32(out var versionNumber)
            || StringOf(version, "when") is not { } when
            || !DateTimeOffset.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var modified))
        {
            throw ConfluenceRequestException.Malformed();
        }

        if (!item.TryGetProperty("body", out var body)
            || body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("storage", out var storage)
            || storage.ValueKind != JsonValueKind.Object
            || StringOf(storage, "value") is not { } storageBody)
        {
            throw ConfluenceRequestException.Malformed();
        }

        var ancestorTitles = AncestorsOf(item)
            .Select(x => x.Title)
            .ToList();
        var access = await AccessOfAsync(item, id, site, credentials, restrictions, cancellationToken);

        return new ConfluencePage(
            id,
            title,
            item.TryGetProperty("space", out var space) ? StringOf(space, "key") ?? string.Empty : string.Empty,
            versionNumber,
            modified.UtcDateTime,
            access == ConfluencePageAccess.Readable ? storageBody : string.Empty,
            ancestorTitles,
            LabelsOf(item),
            WebUrlOf(item, site, id),
            access);
    }

    // Restricted when the page or any ancestor has a read restriction; else unverified when any of them cannot be told
    // (a restriction wherever it is found wins); else readable. The page's own comes with the listing; an ancestor's (and
    // the page's, when the listing does not say) is read once per id and sync. An ancestor without a usable id is never
    // looked up.
    private async Task<ConfluencePageAccess> AccessOfAsync(
        JsonElement item,
        string id,
        Uri site,
        ConfluenceCredentials credentials,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken)
    {
        var own = item.TryGetProperty("restrictions", out var all)
            && all.ValueKind == JsonValueKind.Object
            && all.TryGetProperty("read", out var read)
            && read.ValueKind == JsonValueKind.Object
            && read.TryGetProperty("restrictions", out var readRestrictions)
                ? ReadRestrictions(readRestrictions)
                : null;
        if (own == true)
        {
            return ConfluencePageAccess.Restricted;
        }

        var unverified = false;
        if (own == null)
        {
            var looked = await ReadAccessOfAsync(id, site, credentials, restrictions, cancellationToken);
            if (looked == ConfluencePageAccess.Restricted)
            {
                return ConfluencePageAccess.Restricted;
            }

            unverified = looked == ConfluencePageAccess.Unverified;
        }

        foreach (var ancestor in AncestorsOf(item))
        {
            if (ancestor.Id == null)
            {
                unverified = true;
                continue;
            }

            var looked = await ReadAccessOfAsync(ancestor.Id, site, credentials, restrictions, cancellationToken);
            if (looked == ConfluencePageAccess.Restricted)
            {
                return ConfluencePageAccess.Restricted;
            }

            unverified |= looked == ConfluencePageAccess.Unverified;
        }

        return unverified ? ConfluencePageAccess.Unverified : ConfluencePageAccess.Readable;
    }

    // A content's own read restriction. 403: the site refused the account this content's restrictions (reading them needs
    // permission to view the content), so it counts as restricted. 404 (missing, or not visible to the account), an
    // answer that is not JSON or does not say: unverified. Any other failure (401, 5xx, a rate limit that does not lift)
    // fails the listing.
    private async Task<ConfluencePageAccess> ReadAccessOfAsync(
        string id,
        Uri site,
        ConfluenceCredentials credentials,
        ConfluenceRestrictionCache restrictions,
        CancellationToken cancellationToken)
    {
        if (restrictions.TryGet(id, out var known))
        {
            return known;
        }

        var uri = new Uri(site, $"/wiki/rest/api/content/{id}/restriction/byOperation/read?expand=restrictions.user,restrictions.group");
        using var response = await SendAsync(uri, credentials, cancellationToken);
        var access = response.StatusCode switch
        {
            HttpStatusCode.Forbidden => ConfluencePageAccess.Restricted,
            HttpStatusCode.NotFound => ConfluencePageAccess.Unverified,
            _ when !response.IsSuccessStatusCode => throw ConfluenceRequestException.ForStatus(response.StatusCode),
            _ => await ReadAccessAsync(response, cancellationToken),
        };
        restrictions.Set(id, access);

        return access;
    }

    private static async Task<ConfluencePageAccess> ReadAccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await ReadJsonAsync(response, cancellationToken);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("restrictions", out var entries))
            {
                return ConfluencePageAccess.Unverified;
            }

            return ReadRestrictions(entries) switch
            {
                true => ConfluencePageAccess.Restricted,
                false => ConfluencePageAccess.Readable,
                null => ConfluencePageAccess.Unverified,
            };
        }
        catch (ConfluenceRequestException ex) when (ex.Kind == ConfluenceFailureKind.Malformed)
        {
            return ConfluencePageAccess.Unverified;
        }
    }

    private async Task<JsonDocument> GetJsonAsync(Uri uri, ConfluenceCredentials credentials, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(uri, credentials, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw ConfluenceRequestException.ForStatus(response.StatusCode);
        }

        return await ReadJsonAsync(response, cancellationToken);
    }

    // One request, tried again on 429 and 503 after the wait the site asks for (seconds or a date, at most
    // MaxRetryWait, plus jitter) or a doubling back-off; a longer wait than MaxRetryWait, or the last attempt, answers
    // the response as it is.
    private async Task<HttpResponseMessage> SendAsync(Uri uri, ConfluenceCredentials credentials, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(BeaconHttpClients.Confluence);
        for (var attempt = 1; ; attempt++)
        {
            var response = await SendOnceAsync(client, uri, credentials, cancellationToken);
            if (attempt >= MaxAttempts
                || response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                || RetryDelay(response, attempt, timeProvider.GetUtcNow()) is not { } wait)
            {
                return response;
            }

            response.Dispose();
            await Task.Delay(wait, timeProvider, cancellationToken);
        }
    }

    private static async Task<HttpResponseMessage> SendOnceAsync(
        HttpClient client,
        Uri uri,
        ConfluenceCredentials credentials,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.Email.Trim()}:{credentials.ApiToken.Trim()}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } status)
        {
            // The client's redirect refusal carries the status it refused.
            throw ConfluenceRequestException.ForStatus(status);
        }
        catch (HttpRequestException ex)
        {
            // Name resolution, connection and TLS failures; anything else (the size cap on a declared length, a broken
            // answer) is an answer that could not be read.
            throw ex.HttpRequestError is HttpRequestError.NameResolutionError
                or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError
                or HttpRequestError.ProxyTunnelError
                    ? ConfluenceRequestException.Unreachable()
                    : ConfluenceRequestException.Unreadable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw ConfluenceRequestException.TimedOut();
        }
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);

            return await JsonDocument.ParseAsync(stream, JsonOptions, cancellationToken);
        }
        catch (JsonException)
        {
            throw ConfluenceRequestException.Malformed();
        }
        catch (HttpRequestException)
        {
            throw ConfluenceRequestException.Unreadable();
        }
        catch (IOException)
        {
            throw ConfluenceRequestException.Unreadable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw ConfluenceRequestException.TimedOut();
        }
    }

    private Uri SiteOf(string siteUrl)
    {
        var allowed = hostPolicy.EnsureAllowed(siteUrl);

        return new Uri($"https://{allowed.Host}/", UriKind.Absolute);
    }

    private static void EnsureCredentials(ConfluenceCredentials? credentials)
    {
        var email = credentials?.Email?.Trim();
        var token = credentials?.ApiToken?.Trim();
        if (string.IsNullOrEmpty(email)
            || string.IsNullOrEmpty(token)
            || email.Contains(':')
            || email.Any(char.IsControl)
            || token.Any(char.IsControl))
        {
            throw new KnowledgeSourceRefusedException(CredentialsMessage);
        }
    }

    private static void ValidateSpaceKeys(IReadOnlyList<string> spaceKeys)
    {
        if (spaceKeys.Count == 0)
        {
            throw new KnowledgeSourceRefusedException(NoSpaceKeysMessage);
        }

        if (spaceKeys.Count > MaxSpaceKeys)
        {
            throw new KnowledgeSourceRefusedException(TooManySpaceKeysMessage);
        }

        if (!spaceKeys.All(IsSpaceKey))
        {
            throw new KnowledgeSourceRefusedException(SpaceKeyMessage);
        }
    }

    // ^[A-Za-z0-9_~-]{1,255}$
    private static bool IsSpaceKey(string? key)
    {
        return key is { Length: > 0 and <= MaxSpaceKeyLength }
            && key.All(x => char.IsAsciiLetterOrDigit(x) || x is '_' or '~' or '-');
    }

    private static bool IsLabel(string? label)
    {
        return label is { Length: > 0 and <= MaxLabelLength }
            && !label.Any(x => x is '"' or '\\' || char.IsControl(x));
    }

    private static bool IsPageId(string? id)
    {
        return id is { Length: > 0 and <= MaxRootPageIdLength } && id.All(char.IsAsciiDigit);
    }

    // Values are validated before they get here; quoting and escaping is the second line.
    private static string Quote(string value)
    {
        return $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }

    private static string? IdOf(JsonElement item)
    {
        var id = item.ValueKind == JsonValueKind.Object ? StringOf(item, "id") : null;

        return IsPageId(id) ? id : null;
    }

    private static string? StringOf(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    private static string? NextLinkOf(JsonElement root)
    {
        if (!root.TryGetProperty("_links", out var links) || links.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!links.TryGetProperty("next", out var next) || next.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return next.ValueKind == JsonValueKind.String
            ? next.GetString()
            : throw ConfluenceRequestException.Malformed();
    }

    // Root first. A listing without its ancestors cannot be told restricted or not: malformed.
    private static List<(string? Id, string Title)> AncestorsOf(JsonElement item)
    {
        if (!item.TryGetProperty("ancestors", out var ancestors) || ancestors.ValueKind != JsonValueKind.Array)
        {
            throw ConfluenceRequestException.Malformed();
        }

        return ancestors
            .EnumerateArray()
            .Select(x => (IdOf(x), StringOf(x, "title") ?? string.Empty))
            .ToList();
    }

    private static List<string> LabelsOf(JsonElement item)
    {
        if (!item.TryGetProperty("metadata", out var metadata)
            || metadata.ValueKind != JsonValueKind.Object
            || !metadata.TryGetProperty("labels", out var labels)
            || labels.ValueKind != JsonValueKind.Object
            || !labels.TryGetProperty("results", out var results)
            || results.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return results
            .EnumerateArray()
            .Select(x => StringOf(x, "name"))
            .OfType<string>()
            .ToList();
    }

    // The page's own web link when it stays on the site, else the site's page-by-id link.
    private static string WebUrlOf(JsonElement item, Uri site, string id)
    {
        var webui = item.TryGetProperty("_links", out var links) ? StringOf(links, "webui") : null;
        if (webui != null
            && webui.StartsWith('/')
            && !webui.StartsWith("//", StringComparison.Ordinal)
            && !webui.Contains('\\')
            && Uri.TryCreate(site, webui.StartsWith("/wiki/", StringComparison.Ordinal) ? webui : $"/wiki{webui}", out var page)
            && page.Scheme == Uri.UriSchemeHttps
            && string.Equals(page.Host, site.Host, StringComparison.OrdinalIgnoreCase)
            && page.IsDefaultPort)
        {
            return page.AbsoluteUri;
        }

        return new Uri(site, $"/wiki/pages/viewpage.action?pageId={id}").AbsoluteUri;
    }

    private static bool? HasEntries(JsonElement restrictions, string name)
    {
        if (!restrictions.TryGetProperty(name, out var collection) || collection.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var hasResults = collection.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array;
        if (hasResults && results.GetArrayLength() > 0)
        {
            return true;
        }

        if (collection.TryGetProperty("size", out var size)
            && size.ValueKind == JsonValueKind.Number
            && size.TryGetInt64(out var entries)
            && entries > 0)
        {
            return true;
        }

        return hasResults ? false : null;
    }

    // One paged search: where it starts, its page size and expansions, and whether an unreadable answer is read smaller.
    private sealed record Listing(Uri Site, string Cql, int PageSize, string Expand, bool Shrinkable);
}
