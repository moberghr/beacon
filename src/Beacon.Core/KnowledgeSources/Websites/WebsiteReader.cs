using System.Net;
using System.Text;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Enums;
using Microsoft.Extensions.Options;

namespace Beacon.Core.KnowledgeSources.Websites;

/// <summary>Why a read of a website stopped or is not complete: only <see cref="Complete"/> read everything it found.</summary>
internal enum WebsiteListingStop
{
    Complete = 0,

    /// <summary><c>MaxPagesPerSync</c> pages were requested, or their text reached the most one sync holds.</summary>
    BudgetReached = 1,

    /// <summary>The read took as long as one sync may.</summary>
    TimeBudgetReached = 2,

    /// <summary>The site kept answering that it gets too many requests.</summary>
    RateLimited = 3,

    /// <summary>Many requests in a row failed.</summary>
    SiteFailing = 4,

    /// <summary>A page that could hold links to further pages could not be read.</summary>
    PagesUnread = 5,

    /// <summary>A sitemap that the site's sitemap names could not be read.</summary>
    SitemapUnread = 6,

    /// <summary>The site lists or links more pages than one sync keeps track of.</summary>
    TooManyPages = 7
}

/// <summary>The stable codes of <see cref="WebsiteListingStop"/>, for logs and security events.</summary>
internal static class WebsiteListingStops
{
    public static string CodeOf(WebsiteListingStop stop) => stop switch
    {
        WebsiteListingStop.Complete => ConfluenceListingStops.Complete,
        WebsiteListingStop.BudgetReached => ConfluenceListingStops.BudgetReached,
        WebsiteListingStop.TimeBudgetReached => "time_budget_reached",
        WebsiteListingStop.RateLimited => "rate_limited",
        WebsiteListingStop.SiteFailing => "site_failing",
        WebsiteListingStop.PagesUnread => "pages_unread",
        WebsiteListingStop.SitemapUnread => "sitemap_unread",
        _ => "too_many_pages",
    };
}

/// <summary>Where a website source starts and how it finds its pages.</summary>
internal sealed record WebsiteScope(Uri Address, WebsiteReadMode Mode)
{
    // The compiler-generated ToString prints the address (§1.11).
    public override string ToString() => $"WebsiteScope {{ Mode = {Mode} }}";

    /// <summary>Whether a page at <paramref name="address"/> belongs to the source: on its host and, from a start address, below it.</summary>
    public bool Covers(Uri address)
    {
        return Mode == WebsiteReadMode.StartUrl
            ? WebsiteAddress.IsBelow(Address, address)
            : string.Equals(Address.IdnHost, address.IdnHost, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A page that was read: the path it is stored under, its address, title and text.</summary>
internal sealed record WebsitePage(string Path, Uri Address, string Title, string Markdown, DateTime? LastModifiedUtc)
{
    public override string ToString() => nameof(WebsitePage);
}

/// <summary>
/// What a read of a website found. Paths are compared ignoring case. <see cref="Left"/> are the pages the site says are gone,
/// closed or not to be read; <see cref="Listed"/> every page the site still has, read or not, and says something about the
/// others only when <see cref="IsListingComplete"/>.
/// </summary>
internal sealed record WebsiteReadResult
{
    public required IReadOnlyList<WebsitePage> Pages { get; init; }

    public required IReadOnlySet<string> Left { get; init; }

    public required IReadOnlySet<string> Listed { get; init; }

    /// <summary>Whether every page of the site is known, so a stored one that is not listed has disappeared.</summary>
    public required bool IsListingComplete { get; init; }

    /// <summary>Why not everything was read; the reason the listing is not complete comes first.</summary>
    public required WebsiteListingStop Stop { get; init; }

    /// <summary>Pages that ask for a sign-in, refuse the request or ask not to be indexed.</summary>
    public required int Restricted { get; init; }

    /// <summary>Pages robots.txt keeps Beacon from.</summary>
    public required int Excluded { get; init; }

    public required int Unverified { get; init; }

    public required int Oversized { get; init; }

    public override string ToString() => nameof(WebsiteReadResult);
}

/// <summary>
/// Reads a website's public pages as text. First its <c>robots.txt</c>, which decides what is requested after it and at
/// what pace: a site without one may be read, one whose file cannot be told may not. Then either the pages its sitemap
/// lists, or those reached by following links from the start address and staying below it. Every address is on the
/// source's own host. A failure of the first request (robots.txt, the sitemap, the start page) throws; a later one is
/// counted.
/// </summary>
internal interface IWebsiteReader
{
    /// <param name="scope">What to read.</param>
    /// <param name="storedPaths">The paths of the documents stored already: a sitemap's new pages are read before those.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    Task<WebsiteReadResult> ReadAsync(WebsiteScope scope, IReadOnlySet<string> storedPaths, CancellationToken cancellationToken);

    /// <summary>
    /// Requests robots.txt and the source's own address, and throws <see cref="WebsiteRequestException"/> when a sync could
    /// not start from it. Keeps the configured pace only, not the one robots.txt asks a crawler for: someone waits for it.
    /// </summary>
    Task TestAsync(WebsiteScope scope, CancellationToken cancellationToken);
}

internal sealed class WebsiteReader(
    IWebsiteClient client,
    IOptions<KnowledgeSourceOptions> options,
    TimeProvider timeProvider) : IWebsiteReader
{
    /// <summary>How long one read may take: below the sync's own limit, so what was read is still written and indexed.</summary>
    internal static readonly TimeSpan TimeBudget = TimeSpan.FromMinutes(45);

    /// <summary>The most pages one read keeps track of, whatever number of them it may request.</summary>
    internal const int MaxListedPages = 100_000;

    internal const int MaxSitemaps = 500;

    /// <summary>The most characters of page text one read holds.</summary>
    internal const long MaxTextLength = 128L * 1024 * 1024;

    /// <summary>With this many failed requests in a row the site is left alone until the next sync.</summary>
    internal const int MaxFailuresInRow = 10;

    /// <summary>How long a test may take, waiting for its turn behind a sync of the same host included.</summary>
    internal static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(2);

    public async Task<WebsiteReadResult> ReadAsync(WebsiteScope scope, IReadOnlySet<string> storedPaths, CancellationToken cancellationToken)
    {
        // Two sources: the read's own time ends it with what it has, the caller's cancellation ends the sync.
        using var time = new CancellationTokenSource(TimeBudget, timeProvider);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, time.Token);
        var configured = TimeSpan.FromMilliseconds(options.Value.Website.RequestIntervalMilliseconds);
        var robots = await RobotsAsync(scope.Address, configured, cancellationToken);
        var interval = robots.CrawlDelay > configured ? robots.CrawlDelay.Value : configured;
        if (interval >= TimeBudget)
        {
            // A pause that long leaves no time for a second page: the site does not want to be read this way.
            throw WebsiteRequestException.RobotsDisallowed();
        }

        var state = new ReadState(scope, robots, interval, storedPaths, time.Token);
        if (scope.Mode == WebsiteReadMode.Sitemap)
        {
            await ReadSitemapAsync(state, storedPaths, cancellationToken, bounded.Token);
        }
        else
        {
            await FollowLinksAsync(state, cancellationToken, bounded.Token);
        }

        // Pages were answered, and none had text: a site that writes its pages with JavaScript, not one that lost them.
        if (state.Pages.Count == 0 && state.Empty > 0 && state.Restricted + state.Failures + state.Oversized == 0)
        {
            throw WebsiteRequestException.NoText();
        }

        return state.ToResult();
    }

    public async Task TestAsync(WebsiteScope scope, CancellationToken cancellationToken)
    {
        using var time = new CancellationTokenSource(TestTimeout, timeProvider);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, time.Token);
        try
        {
            await RequestAsync(scope, bounded.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A sync of the same host keeps a long pause: there is no turn for the test now.
            throw WebsiteRequestException.ForStatus(HttpStatusCode.TooManyRequests);
        }
    }

    private async Task RequestAsync(WebsiteScope scope, CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMilliseconds(options.Value.Website.RequestIntervalMilliseconds);
        var robots = await RobotsAsync(scope.Address, interval, cancellationToken);
        var state = new ReadState(scope, robots, interval, new HashSet<string>(), CancellationToken.None);
        if (scope.Mode == WebsiteReadMode.Sitemap)
        {
            var sitemap = await SitemapAsync(state, scope.Address, MaxListedPages, cancellationToken);
            var isOnHost = sitemap.Pages
                .Select(x => x.Location)
                .Concat(sitemap.Sitemaps)
                .Any(x => WebsiteAddress.Resolve(scope.Address, x) != null);
            if (!isOnHost)
            {
                throw WebsiteRequestException.NoPages();
            }

            return;
        }

        await FirstPageAsync(state, cancellationToken);
    }

    // RFC 9309: a site that answers "not there" has no rules; one that cannot say must not be read.
    private async Task<WebsiteRobots> RobotsAsync(Uri address, TimeSpan interval, CancellationToken cancellationToken)
    {
        WebsiteAnswer answer;
        try
        {
            var request = new WebsiteRequest(new Uri(address, "/robots.txt"), interval, _ => true) { KeepBytes = WebsiteRobots.MaxBytes };
            answer = await client.GetAsync(request, cancellationToken);
        }
        catch (WebsiteRequestException ex) when (ex.Kind is not (WebsiteFailureKind.Unreachable or WebsiteFailureKind.TimedOut))
        {
            throw WebsiteRequestException.RobotsUnreadable();
        }

        if (answer.Body == null)
        {
            return (int)answer.Status is >= 400 and <= 499 && answer.Status != HttpStatusCode.TooManyRequests
                ? WebsiteRobots.AllowAll
                : throw WebsiteRequestException.RobotsUnreadable();
        }

        var text = Encoding.UTF8.GetString(answer.Body);

        // A file cut at the limit ends in half a line, which could say something else than the whole one.
        return WebsiteRobots.Parse(answer.Body.Length < WebsiteRobots.MaxBytes ? text : text[..(text.LastIndexOf('\n') + 1)]);
    }

    private async Task ReadSitemapAsync(ReadState state, IReadOnlySet<string> storedPaths, CancellationToken cancellationToken, CancellationToken bounded)
    {
        var listed = await ListSitemapAsync(state, cancellationToken, bounded);
        foreach (var path in listed.Keys)
        {
            state.Listed.Add(path);
        }

        // The pages without a document first, then the rest in another order each time, so that a site with more pages than
        // one sync reads is still read whole over several.
        var pages = listed.Values.ToArray();
        Random.Shared.Shuffle(pages);
        var ordered = pages
            .OrderBy(x => storedPaths.Contains(x.Path) ? 1 : 0)
            .ToList();
        foreach (var page in ordered)
        {
            if (!CanGoOn(state))
            {
                return;
            }

            var read = await ReadPageAsync(state, page.Path, page.Address, cancellationToken, bounded);
            if (read == null)
            {
                continue;
            }

            // Two listed addresses of one page: it is kept under the one it is served at.
            var servedPath = WebsiteAddress.PathOf(read.Address);
            if (servedPath != page.Path && listed.ContainsKey(servedPath))
            {
                state.Left.Add(page.Path);
                continue;
            }

            state.Keep(page.Path, read, page.LastModifiedUtc);
        }
    }

    // The pages of the sitemap and of every sitemap it names, by path as written: only the site knows whether two paths
    // that differ in case are one page.
    private async Task<Dictionary<string, ListedPage>> ListSitemapAsync(ReadState state, CancellationToken cancellationToken, CancellationToken bounded)
    {
        var listed = new Dictionary<string, ListedPage>(StringComparer.Ordinal);
        var root = state.Scope.Address;
        var seen = new HashSet<string>(StringComparer.Ordinal) { root.AbsoluteUri };
        var waiting = new Queue<Uri>([root]);
        var hasEntries = false;
        while (waiting.TryDequeue(out var address))
        {
            WebsiteSitemap sitemap;
            try
            {
                sitemap = await SitemapAsync(state, address, MaxListedPages, address == root ? cancellationToken : bounded);
            }
            catch (OperationCanceledException) when (state.IsTimeUp && !cancellationToken.IsCancellationRequested)
            {
                state.ListingStop(WebsiteListingStop.TimeBudgetReached);
                break;
            }
            catch (WebsiteRequestException) when (address != root)
            {
                state.ListingStop(WebsiteListingStop.SitemapUnread);
                continue;
            }

            hasEntries |= sitemap.Pages.Count > 0;
            if (sitemap.IsCut)
            {
                state.ListingStop(WebsiteListingStop.TooManyPages);
            }

            foreach (var entry in sitemap.Pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (state.IsTimeUp)
                {
                    state.ListingStop(WebsiteListingStop.TimeBudgetReached);
                    return listed;
                }

                if (WebsiteAddress.Resolve(address, entry.Location) is not { } page || WebsiteAddress.IsFile(page))
                {
                    continue;
                }

                var path = WebsiteAddress.PathOf(page);
                if (listed.ContainsKey(path))
                {
                    continue;
                }

                if (listed.Count + state.Excluded.Count >= MaxListedPages)
                {
                    state.ListingStop(WebsiteListingStop.TooManyPages);
                    return listed;
                }

                if (!state.Admits(path, page))
                {
                    continue;
                }

                listed.Add(path, new ListedPage(path, page, entry.LastModifiedUtc));
            }

            foreach (var location in sitemap.Sitemaps)
            {
                if (WebsiteAddress.Resolve(address, location) is not { } next)
                {
                    // On another host, or no address: it may list pages of this one, which must not pass for unlisted.
                    state.ListingStop(WebsiteListingStop.SitemapUnread);
                    continue;
                }

                if (!seen.Add(next.AbsoluteUri))
                {
                    continue;
                }

                if (seen.Count > MaxSitemaps)
                {
                    state.ListingStop(WebsiteListingStop.TooManyPages);
                    break;
                }

                waiting.Enqueue(next);
            }
        }

        if (hasEntries && listed.Count == 0 && state.Excluded.Count == 0)
        {
            throw WebsiteRequestException.NoPages();
        }

        return listed;
    }

    private async Task<WebsiteSitemap> SitemapAsync(ReadState state, Uri address, int maxEntries, CancellationToken cancellationToken)
    {
        if (!state.Robots.Allows(address))
        {
            throw WebsiteRequestException.RobotsDisallowed();
        }

        var answer = await client.GetAsync(new WebsiteRequest(address, state.Interval, state.Robots.Allows), cancellationToken);
        if (answer.Body == null)
        {
            throw WebsiteRequestException.ForStatus(answer.Status);
        }

        return WebsiteSitemap.Parse(answer.Body, maxEntries);
    }

    // Breadth first, so that a site cut short by the budget is read near its start.
    private async Task FollowLinksAsync(ReadState state, CancellationToken cancellationToken, CancellationToken bounded)
    {
        var start = await FirstPageAsync(state, cancellationToken);
        var seen = new HashSet<string>(StringComparer.Ordinal) { WebsiteAddress.PathOf(state.Scope.Address) };
        var waiting = new Queue<Uri>();
        Take(start);
        while (waiting.TryPeek(out var address))
        {
            if (!CanGoOn(state))
            {
                state.ListingStop(state.Stop);
                return;
            }

            waiting.Dequeue();
            var path = WebsiteAddress.PathOf(address);
            if (await ReadPageAsync(state, path, address, cancellationToken, bounded) is not { } read)
            {
                continue;
            }

            if (WebsiteAddress.PathOf(read.Address) != path)
            {
                state.Left.Add(path);
            }

            Take(read);
        }

        if (state.Unverified > 0 || state.Oversized > 0)
        {
            state.ListingStop(WebsiteListingStop.PagesUnread);
        }

        if (state.Stop != WebsiteListingStop.Complete)
        {
            state.ListingStop(state.Stop);
        }

        void Take(ReadPage page)
        {
            // Links lead to one page by several addresses: it is kept once, under the one it is served at.
            var path = WebsiteAddress.PathOf(page.Address);
            seen.Add(path);
            state.Listed.Add(path);
            state.Keep(path, page, null);
            if (page.Text.NoFollow)
            {
                return;
            }

            if (page.Text.HasMoreLinks)
            {
                state.ListingStop(WebsiteListingStop.TooManyPages);
            }

            foreach (var link in page.Text.Links)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (state.IsTimeUp)
                {
                    state.ListingStop(WebsiteListingStop.TimeBudgetReached);
                    return;
                }

                // An address with a query is a view of a page (a filter, a sort, a calendar) more often than a page.
                if (WebsiteAddress.Resolve(page.Address, link) is not { } next
                    || next.Query.Length > 0
                    || WebsiteAddress.IsFile(next)
                    || !state.Scope.Covers(next))
                {
                    continue;
                }

                if (seen.Count >= MaxListedPages)
                {
                    state.ListingStop(WebsiteListingStop.TooManyPages);
                    return;
                }

                var nextPath = WebsiteAddress.PathOf(next);
                if (seen.Add(nextPath) && state.Admits(nextPath, next))
                {
                    state.Listed.Add(nextPath);
                    waiting.Enqueue(next);
                }
            }
        }
    }

    // The start page. A site is not empty because its first page fails, so nothing goes on without it.
    private async Task<ReadPage> FirstPageAsync(ReadState state, CancellationToken cancellationToken)
    {
        var address = state.Scope.Address;
        if (!state.Robots.Allows(address))
        {
            throw WebsiteRequestException.RobotsDisallowed();
        }

        state.Requested++;
        var answer = await client.GetAsync(PageRequest(state, address), cancellationToken);
        if (!IsPage(answer.Status))
        {
            throw WebsiteRequestException.ForStatus(answer.Status);
        }

        return answer.Body == null
            ? throw WebsiteRequestException.Malformed()
            : new ReadPage(answer.Address, WebsitePageText.Read(answer.Body, answer.Charset, answer.Address, answer.RobotsTags), answer.LastModifiedUtc);
    }

    // One page, or null when it gives no text to keep: what became of it is counted in the state.
    private async Task<ReadPage?> ReadPageAsync(ReadState state, string path, Uri address, CancellationToken cancellationToken, CancellationToken bounded)
    {
        state.Requested++;
        WebsiteAnswer answer;
        try
        {
            answer = await client.GetAsync(PageRequest(state, address), bounded);
        }
        catch (OperationCanceledException) when (state.IsTimeUp && !cancellationToken.IsCancellationRequested)
        {
            state.Stop = WebsiteListingStop.TimeBudgetReached;
            state.Listed.Add(path);

            return null;
        }
        catch (WebsiteRequestException ex)
        {
            Failed(state, path, ex.Kind);

            return null;
        }

        if (answer.Status == HttpStatusCode.TooManyRequests)
        {
            state.Listed.Add(path);
            state.Failures++;
            state.Stop = WebsiteListingStop.RateLimited;

            return null;
        }

        if (!IsPage(answer.Status) && answer.Status is not (HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
        {
            Failed(state, path, WebsiteFailureKind.HttpStatus);

            return null;
        }

        if (answer.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            state.Refused(path);

            return null;
        }

        state.EndFailures();
        if (answer.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            state.Left.Add(path);

            return null;
        }

        if (answer.Body == null)
        {
            state.WithoutText(path);

            return null;
        }

        try
        {
            return new ReadPage(answer.Address, WebsitePageText.Read(answer.Body, answer.Charset, answer.Address, answer.RobotsTags), answer.LastModifiedUtc);
        }
        catch (WebsiteRequestException ex)
        {
            Failed(state, path, ex.Kind);

            return null;
        }
    }

    private static void Failed(ReadState state, string path, WebsiteFailureKind kind)
    {
        // The page moved to where the source does not read.
        if (kind == WebsiteFailureKind.Moved)
        {
            state.EndFailures();
            state.Left.Add(path);
            return;
        }

        state.Listed.Add(path);
        if (kind == WebsiteFailureKind.Unreadable)
        {
            state.Oversized++;
            return;
        }

        state.Failures++;
        state.AddFailure();
    }

    // An accepted (202), empty or partial answer is not the page, whatever its body says.
    private static bool IsPage(HttpStatusCode status) => status is HttpStatusCode.OK or HttpStatusCode.NonAuthoritativeInformation;

    private bool CanGoOn(ReadState state)
    {
        if (state.Stop != WebsiteListingStop.Complete)
        {
            return false;
        }

        if (state.Requested >= options.Value.MaxPagesPerSync || state.TextLength >= MaxTextLength)
        {
            state.Stop = WebsiteListingStop.BudgetReached;
        }
        else if (state.IsTimeUp)
        {
            state.Stop = WebsiteListingStop.TimeBudgetReached;
        }

        return state.Stop == WebsiteListingStop.Complete;
    }

    private static WebsiteRequest PageRequest(ReadState state, Uri address)
    {
        return new WebsiteRequest(address, state.Interval, x => state.Scope.Covers(x) && state.Robots.Allows(x))
        {
            Reads = x => x is null or "text/html" or "application/xhtml+xml"
        };
    }

    private sealed record ListedPage(string Path, Uri Address, DateTime? LastModifiedUtc)
    {
        public override string ToString() => nameof(ListedPage);
    }

    private sealed record ReadPage(Uri Address, WebsitePageText Text, DateTime? LastModifiedUtc)
    {
        public override string ToString() => nameof(ReadPage);
    }

    // Collects paths as written. Documents are stored ignoring case, so only the result compares them that way: a wrongly
    // spelled link that leads nowhere says nothing about the page it means.
    private sealed class ReadState(WebsiteScope scope, WebsiteRobots robots, TimeSpan interval, IReadOnlySet<string> storedPaths, CancellationToken time)
    {
        private readonly Dictionary<string, WebsitePage> _pages = new(StringComparer.OrdinalIgnoreCase);

        private readonly List<string> _refusedInRow = [];

        private int _failuresInRow;

        private int _lostText;

        private WebsiteListingStop _listingStop;

        public WebsiteScope Scope => scope;

        public WebsiteRobots Robots => robots;

        public TimeSpan Interval => interval;

        public bool IsTimeUp => time.IsCancellationRequested;

        public IReadOnlyCollection<WebsitePage> Pages => _pages.Values;

        public HashSet<string> Listed { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Left { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Excluded { get; } = new(StringComparer.Ordinal);

        public int Requested { get; set; }

        public int Restricted { get; private set; }

        /// <summary>Pages that could not be read this time.</summary>
        public int Failures { get; set; }

        /// <summary>Those, and the pages with a document that gave no text this time.</summary>
        public int Unverified => Failures + _lostText;

        public int Oversized { get; set; }

        public int Empty { get; private set; }

        public long TextLength { get; private set; }

        public WebsiteListingStop Stop { get; set; }

        /// <summary>Notes that not every page of the site is known; the first reason stays.</summary>
        public void ListingStop(WebsiteListingStop reason)
        {
            _listingStop = _listingStop == WebsiteListingStop.Complete ? reason : _listingStop;
        }

        /// <summary>Whether robots.txt lets the page be requested; one it does not is counted and left.</summary>
        public bool Admits(string path, Uri address)
        {
            if (robots.Allows(address))
            {
                return true;
            }

            Excluded.Add(path);
            Left.Add(path);

            return false;
        }

        public void Keep(string path, ReadPage page, DateTime? listedTime)
        {
            if (page.Text.NoIndex)
            {
                Restricted++;
                Left.Add(path);
                return;
            }

            if (page.Text.Markdown.Length == 0)
            {
                WithoutText(path);
                return;
            }

            if (_pages.TryAdd(path, new WebsitePage(path, page.Address, page.Text.Title, page.Text.Markdown, listedTime ?? page.LastModifiedUtc)))
            {
                TextLength += page.Text.Markdown.Length;
            }
        }

        /// <summary>An answer without text: nothing to store, and no reason to give up the text a document holds.</summary>
        public void WithoutText(string path)
        {
            Empty++;
            Listed.Add(path);
            _lostText += storedPaths.Contains(path) ? 1 : 0;
        }

        /// <summary>
        /// The page is closed. Many pages with a document closed one after another are more likely a site that turns
        /// Beacon away: then the read ends and they keep their documents.
        /// </summary>
        public void Refused(string path)
        {
            Restricted++;
            Left.Add(path);
            if (!storedPaths.Contains(path))
            {
                return;
            }

            if (scope.Mode == WebsiteReadMode.StartUrl)
            {
                // Its links are not known. The next read finds it without a document and goes by what is left.
                ListingStop(WebsiteListingStop.PagesUnread);
            }

            _refusedInRow.Add(path);
            AddFailure();
        }

        public void AddFailure()
        {
            _failuresInRow++;
            if (_failuresInRow < MaxFailuresInRow)
            {
                return;
            }

            Stop = WebsiteListingStop.SiteFailing;
            Restricted -= _refusedInRow.Count;
            Failures += _refusedInRow.Count;
            Left.ExceptWith(_refusedInRow);
            Listed.UnionWith(_refusedInRow);
            _refusedInRow.Clear();
        }

        public void EndFailures()
        {
            _failuresInRow = 0;
            _refusedInRow.Clear();
        }

        public WebsiteReadResult ToResult()
        {
            Listed.ExceptWith(Left);
            var listed = Listed
                .Concat(_pages.Keys)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var left = Left
                .Where(x => !listed.Contains(x))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return new WebsiteReadResult
            {
                Pages = _pages.Values.ToList(),
                Left = left,
                Listed = listed,
                IsListingComplete = _listingStop == WebsiteListingStop.Complete,
                Stop = _listingStop == WebsiteListingStop.Complete ? Stop : _listingStop,
                Restricted = Restricted,
                Excluded = Excluded.Count,
                Unverified = Unverified,
                Oversized = Oversized
            };
        }
    }
}
