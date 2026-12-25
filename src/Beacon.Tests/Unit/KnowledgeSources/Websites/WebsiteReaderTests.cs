using System.Net;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources.Websites;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources.Websites;

/// <summary>
/// Which pages of a site are requested and what is concluded from the answers: robots.txt first, the start address or the
/// sitemap as the bounds, and a listing that counts as complete only when nothing was left unread that could hold a page.
/// </summary>
[TestFixture]
public class WebsiteReaderTests
{
    private const string Host = "docs.example.com";

    private FakeSite _site = null!;
    private FakeTimeProvider _time = null!;
    private KnowledgeSourceOptions _options = null!;

    [SetUp]
    public void SetUp()
    {
        _site = new FakeSite();
        _time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        _options = new KnowledgeSourceOptions { Website = { Enabled = true, RequestIntervalMilliseconds = 0 } };
    }

    [TearDown]
    public void TearDown() => _site.Dispose();

    [Test]
    public async Task FromAStartAddress_LinkedPagesBelowItAreRead_Once_AndNothingElse()
    {
        _site
            .Page("/guide/", "<a href=a>A</a><a href='/guide/a/#x'>A</a><a href=/other>Other</a><a href=https://evil.test/guide/>Evil</a><a href='b?sort=1'>Sorted</a><a href=c.pdf>File</a>")
            .Page("/guide/a", "<p>Text</p><a href=/guide/>Back</a>");

        var result = await ReadAsync("/guide/");

        _site.Requests[0].RequestUri!.PathAndQuery.Should().Be("/robots.txt", "robots.txt decides about everything after it");
        _site.Paths.Should().Equal("/guide/", "/guide/a");
        result.Pages.Select(x => x.Path).Should().Equal($"{Host}/guide", $"{Host}/guide/a");
        result.IsListingComplete.Should().BeTrue();
        result.Stop.Should().Be(WebsiteListingStop.Complete);
    }

    [Test]
    public async Task PagesRobotsTxtDisallows_AreNotRequested_NotEvenThroughARedirect()
    {
        _site
            .Robots("User-agent: *\nDisallow: /private")
            .Page("/", "<a href=/private/a>P</a><a href=/moved>M</a><p>Text</p>")
            .Redirect("/moved", "/private/b");

        var result = await ReadAsync("/");

        _site.Paths.Should().Equal("/", "/moved");
        result.Excluded.Should().Be(1);
        result.Left.Should().BeEquivalentTo($"{Host}/private/a", $"{Host}/moved");
        result.IsListingComplete.Should().BeTrue();
    }

    [TestCase(HttpStatusCode.InternalServerError)]
    [TestCase(HttpStatusCode.NotImplemented)]
    public async Task WhileRobotsTxtCannotBeRead_NothingElseIsRequested(HttpStatusCode status)
    {
        _site.Status("/robots.txt", status).Page("/", "<p>Text</p>");

        (await FailureAsync("/")).Should().Be(WebsiteFailureKind.RobotsUnreadable);

        _site.Paths.Should().BeEmpty();
    }

    [Test]
    public async Task AStartAddressRobotsTxtDisallows_OrAPauseLongerThanASync_IsRefused()
    {
        _site.Robots("User-agent: *\nDisallow: /").Page("/", "<p>Text</p>");
        (await FailureAsync("/")).Should().Be(WebsiteFailureKind.RobotsDisallowed);

        _site.Robots("User-agent: *\nCrawl-delay: 86400");
        (await FailureAsync("/")).Should().Be(WebsiteFailureKind.RobotsDisallowed);

        _site.Paths.Should().BeEmpty();
    }

    [Test]
    public async Task TheSitesCrawlDelay_IsKeptWhenItIsLonger()
    {
        _site.Robots("User-agent: *\nCrawl-delay: 30").Page("/", "<a href=/a>A</a>").Page("/a", "<p>Text</p>");
        var sent = new List<(string Path, DateTimeOffset Time)>();
        _site.OnRequest = x => sent.Add((x, _time.GetUtcNow()));

        var read = ReadAsync("/");
        for (var i = 0; i < 100 && !read.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        (await read.WaitAsync(TimeSpan.FromSeconds(5))).Pages.Should().HaveCount(2);
        (sent[1].Time - sent[0].Time).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(30), "the start page waits its turn after robots.txt");
        (sent[2].Time - sent[1].Time).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(30));
    }

    [TestCase(HttpStatusCode.NotFound, 0)]
    [TestCase(HttpStatusCode.Gone, 0)]
    [TestCase(HttpStatusCode.Unauthorized, 1)]
    [TestCase(HttpStatusCode.Forbidden, 1)]
    public async Task APageThatIsGoneOrClosed_IsLeft_AndTheListingStaysComplete(HttpStatusCode status, int restricted)
    {
        _site.Page("/", "<p>Text</p><a href=/a>A</a>").Status("/a", status);

        var result = await ReadAsync("/");

        result.Left.Should().Equal($"{Host}/a");
        result.Restricted.Should().Be(restricted);
        result.IsListingComplete.Should().BeTrue();
    }

    [Test]
    public async Task APageThatFails_IsKept_AndLeavesTheListingIncomplete()
    {
        _site.Page("/", "<p>Text</p><a href=/a>A</a>").Status("/a", HttpStatusCode.InternalServerError);

        var result = await ReadAsync("/");

        result.Left.Should().BeEmpty();
        result.Listed.Should().Contain($"{Host}/a");
        result.Unverified.Should().Be(1);
        result.IsListingComplete.Should().BeFalse("its links are unknown");
        result.Stop.Should().Be(WebsiteListingStop.PagesUnread);
    }

    [Test]
    public async Task APageThatAsksNotToBeIndexed_IsNotKept_ButItsLinksAreFollowed()
    {
        _site
            .Answer("/", () => FakeSite.Html("<meta name=robots content=noindex><p>Index</p><a href=/a>A</a>"))
            .Page("/a", "<p>Text</p>");

        var result = await ReadAsync("/");

        result.Pages.Select(x => x.Path).Should().Equal($"{Host}/a");
        result.Restricted.Should().Be(1);
    }

    [Test]
    public async Task ThePageLimit_EndsTheRead_WithAnIncompleteListing()
    {
        _options.MaxPagesPerSync = 2;
        _site.Page("/", "<p>T</p><a href=/a>A</a><a href=/b>B</a>").Page("/a", "<p>T</p>").Page("/b", "<p>T</p>");

        var result = await ReadAsync("/");

        _site.Paths.Should().Equal("/", "/a");
        result.IsListingComplete.Should().BeFalse();
        result.Stop.Should().Be(WebsiteListingStop.BudgetReached);
    }

    [Test]
    public async Task TheTimeLimit_EndsTheRead_WithWhatWasRead()
    {
        _site.Page("/", "<p>T</p><a href=/a>A</a><a href=/b>B</a>").Page("/a", "<p>T</p>").Page("/b", "<p>T</p>");
        _site.OnRequest = x =>
        {
            if (x == "/a")
            {
                _time.Advance(WebsiteReader.TimeBudget);
            }
        };

        var result = await ReadAsync("/");

        result.Pages.Select(x => x.Path).Should().Equal(Host);
        result.Stop.Should().Be(WebsiteListingStop.TimeBudgetReached);
        result.IsListingComplete.Should().BeFalse();
    }

    [Test]
    public async Task ASiteThatKeepsFailing_IsLeftAlone()
    {
        var links = Enumerable.Range(0, 30).Select(x => $"/p{x}").ToList();
        _site.Page("/", "<p>T</p>" + string.Concat(links.Select(x => $"<a href={x}>x</a>")));
        foreach (var link in links)
        {
            _site.Status(link, HttpStatusCode.InternalServerError);
        }

        var result = await ReadAsync("/");

        _site.Paths.Should().HaveCount(1 + WebsiteReader.MaxFailuresInRow);
        result.Stop.Should().Be(WebsiteListingStop.SiteFailing);
        result.IsListingComplete.Should().BeFalse();
    }

    [Test]
    public async Task ASiteThatNeedsJavaScript_IsSaidSo_AndGivesNoListing()
    {
        _site.Answer("/", () => FakeSite.Html("<body><div id=root></div><script src=app.js></script></body>"));

        (await FailureAsync("/")).Should().Be(WebsiteFailureKind.NoText);
    }

    [Test]
    public async Task AFailingStartPage_FailsTheRead()
    {
        _site.Status("/", HttpStatusCode.NotFound);

        (await FailureAsync("/")).Should().Be(WebsiteFailureKind.HttpStatus);
    }

    [Test]
    public async Task ASitemap_GivesThePagesOfItsHost_ThroughTheSitemapsItNames()
    {
        _site
            .Answer("/sitemap.xml", () => Index($"{FakeSite.Origin}/s1.xml", $"{FakeSite.Origin}/sitemap.xml"))
            .Sitemap("/s1.xml", $"{FakeSite.Origin}/a", $"{FakeSite.Origin}/list?page=2", "https://evil.test/b", $"{FakeSite.Origin}/c.pdf")
            .Page("/a", "<p>Text</p><a href=/not-listed>x</a>")
            .Page("/list?page=2", "<p>List</p>");

        var result = await ReadAsync("/sitemap.xml", WebsiteReadMode.Sitemap);

        _site.Paths.Should().BeEquivalentTo("/sitemap.xml", "/s1.xml", "/a", "/list?page=2");
        result.Pages.Select(x => x.Path).Should().BeEquivalentTo($"{Host}/a", $"{Host}/list?page=2");
        result.IsListingComplete.Should().BeTrue();
    }

    [Test]
    public async Task OverThePageLimit_ASitemapsNewPagesComeFirst_AndTheListingIsStillComplete()
    {
        _options.MaxPagesPerSync = 1;
        _site
            .Sitemap("/sitemap.xml", $"{FakeSite.Origin}/a", $"{FakeSite.Origin}/b", $"{FakeSite.Origin}/new")
            .Page("/new", "<p>Text</p>");

        var result = await ReadAsync("/sitemap.xml", WebsiteReadMode.Sitemap, $"{Host}/a", $"{Host}/b");

        result.Pages.Select(x => x.Path).Should().Equal($"{Host}/new");
        result.Listed.Should().BeEquivalentTo($"{Host}/a", $"{Host}/b", $"{Host}/new");
        result.IsListingComplete.Should().BeTrue();
        result.Stop.Should().Be(WebsiteListingStop.BudgetReached);
    }

    [Test]
    public async Task ANamedSitemapThatFails_LeavesTheListingIncomplete()
    {
        _site
            .Answer("/sitemap.xml", () => Index("/s1.xml", "/s2.xml"))
            .Sitemap("/s1.xml", $"{FakeSite.Origin}/a")
            .Page("/a", "<p>Text</p>");

        var result = await ReadAsync("/sitemap.xml", WebsiteReadMode.Sitemap);

        result.Pages.Should().ContainSingle();
        result.IsListingComplete.Should().BeFalse();
        result.Stop.Should().Be(WebsiteListingStop.SitemapUnread);
    }

    [Test]
    public async Task ASitemapOfAnotherHostOnly_IsAMistake_NotAnEmptySite()
    {
        _site.Sitemap("/sitemap.xml", "https://www.example.com/a");

        (await FailureAsync("/sitemap.xml", WebsiteReadMode.Sitemap)).Should().Be(WebsiteFailureKind.NoPages);
    }

    [Test]
    public async Task ASitemapOnAnotherHost_IsNotRequested_AndLeavesTheListingIncomplete()
    {
        _site
            .Answer("/sitemap.xml", () => Index("/s1.xml", "https://cdn.example.com/s2.xml"))
            .Sitemap("/s1.xml", $"{FakeSite.Origin}/a")
            .Page("/a", "<p>Text</p>");

        var result = await ReadAsync("/sitemap.xml", WebsiteReadMode.Sitemap);

        _site.Requests.Should().OnlyContain(x => x.RequestUri!.Host == Host);
        result.IsListingComplete.Should().BeFalse("it may list pages of this host");
        result.Stop.Should().Be(WebsiteListingStop.SitemapUnread);
    }

    [TestCase("http://xn--\u00e9.com/")]
    [TestCase("//\u00e9-.com/x")]
    public async Task AnAddressWithAnInvalidHostName_IsPassedOver(string address)
    {
        _site
            .Page("/", $"<p>Text</p><a href='{address}'>x</a><a href=/a>A</a>")
            .Page("/a", "<p>Text</p>")
            .Sitemap("/sitemap.xml", address, $"{FakeSite.Origin}/a");

        (await ReadAsync("/")).Pages.Should().HaveCount(2);
        (await ReadAsync("/sitemap.xml", WebsiteReadMode.Sitemap)).Pages.Should().ContainSingle();
    }

    [Test]
    public async Task ALinkSpelledInAnotherCase_ThatLeadsNowhere_DoesNotTakeThePageAway()
    {
        _site
            .Page("/", "<p>Text</p><a href=/Setup>Typo</a><a href=/setup>Setup</a>")
            .Page("/setup", "<p>Setup</p>")
            .Sitemap("/sitemap.xml", $"{FakeSite.Origin}/Setup", $"{FakeSite.Origin}/setup");

        var linked = await ReadAsync("/", stored: $"{Host}/setup");
        var listed = await ReadAsync("/sitemap.xml", WebsiteReadMode.Sitemap, $"{Host}/setup");

        linked.Pages.Select(x => x.Path).Should().Contain($"{Host}/setup");
        linked.Left.Should().BeEmpty();
        listed.Pages.Select(x => x.Path).Should().Equal($"{Host}/setup");
        listed.Left.Should().BeEmpty();
    }

    [Test]
    public async Task ALinkThatLeadsNowhere_DoesNotTakeAway_WhatWasNotReadYet()
    {
        _options.MaxPagesPerSync = 2;
        _site.Page("/", "<p>Text</p><a href=/Setup>Typo</a><a href=/setup>Setup</a>").Page("/setup", "<p>Setup</p>");

        var result = await ReadAsync("/", stored: $"{Host}/setup");

        result.Stop.Should().Be(WebsiteListingStop.BudgetReached);
        result.Left.Should().BeEmpty();
    }

    [TestCase("empty")]
    [TestCase("accepted")]
    [TestCase("json")]
    public async Task APageWithADocument_ThatGivesNoText_KeepsIt_AndLeavesTheListingIncomplete(string answer)
    {
        _site
            .Page("/", "<p>Text</p><a href=/a>A</a>")
            .Answer("/a", () => answer switch
            {
                "empty" => FakeSite.Html("<script src=challenge.js></script>"),
                "accepted" => new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("<p>Wait</p>") },
                _ => FakeSite.Text("{}", "application/json")
            });

        var result = await ReadAsync("/", stored: $"{Host}/a");

        result.Pages.Select(x => x.Path).Should().Equal(Host);
        result.Left.Should().BeEmpty();
        result.Listed.Should().Contain($"{Host}/a");
        result.Unverified.Should().Be(1);
        result.IsListingComplete.Should().BeFalse();
    }

    [Test]
    public async Task APageWithoutText_ThatNeverHadADocument_IsNoNotice()
    {
        _site.Page("/", "<p>Text</p><a href=/a>A</a>").Page("/a", string.Empty);

        var result = await ReadAsync("/");

        result.Unverified.Should().Be(0);
        result.IsListingComplete.Should().BeTrue();
    }

    [Test]
    public async Task ManyStoredPagesClosedInARow_EndTheRead_AndKeepTheirDocuments()
    {
        var links = Enumerable.Range(0, 30).Select(x => $"/p{x}").ToList();
        _site.Page("/", "<p>T</p>" + string.Concat(links.Select(x => $"<a href={x}>x</a>")));
        foreach (var link in links)
        {
            _site.Status(link, HttpStatusCode.Forbidden);
        }

        var stored = await ReadAsync("/", stored: links.Select(x => Host + x).ToArray());

        _site.Paths.Should().HaveCount(1 + WebsiteReader.MaxFailuresInRow);
        stored.Stop.Should().Be(WebsiteListingStop.PagesUnread);
        stored.IsListingComplete.Should().BeFalse();
        stored.Left.Should().BeEmpty();
        stored.Restricted.Should().Be(0);
        stored.Unverified.Should().Be(WebsiteReader.MaxFailuresInRow);

        var never = await ReadAsync("/");

        never.Restricted.Should().Be(30, "a closed part of a site is no failure");
        never.IsListingComplete.Should().BeTrue();
    }

    [Test]
    public async Task APageWithMoreLinksThanAreKept_LeavesTheListingIncomplete()
    {
        _options.MaxPagesPerSync = 1;
        _site.Page("/", "<p>T</p>" + string.Concat(Enumerable.Range(0, WebsitePageText.MaxLinks + 1).Select(x => $"<a href={x}>x</a>")));

        var result = await ReadAsync("/");

        result.IsListingComplete.Should().BeFalse();
        result.Stop.Should().Be(WebsiteListingStop.TooManyPages);
    }

    [Test]
    public async Task ATestBehindASyncWithALongPause_IsToldToTryLater()
    {
        _site.Page("/", "<p>Text</p>");
        var pacer = new WebsiteRequestPacer(_time);
        await pacer.WaitAsync(Host, TimeSpan.Zero, CancellationToken.None);
        using var sync = new CancellationTokenSource();
        var waiting = pacer.WaitAsync(Host, TimeSpan.FromMinutes(40), sync.Token);
        var reader = new WebsiteReader(new WebsiteClient(_site, pacer, _time), Options.Create(_options), _time);

        var test = reader.TestAsync(Scope("/", WebsiteReadMode.StartUrl), CancellationToken.None);
        _time.Advance(WebsiteReader.TestTimeout);

        var failure = await ((Func<Task>)(() => test.WaitAsync(TimeSpan.FromSeconds(5)))).Should().ThrowAsync<WebsiteRequestException>();
        failure.Which.StatusCode.Should().Be(429);
        _site.Requests.Should().BeEmpty();
        await sync.CancelAsync();
        await ((Func<Task>)(() => waiting)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task ATest_AsksForRobotsTxtAndTheAddressOnly()
    {
        _site.Page("/", "<a href=/a>A</a><p>Text</p>").Sitemap("/sitemap.xml", $"{FakeSite.Origin}/a");

        await Reader().TestAsync(Scope("/", WebsiteReadMode.StartUrl), CancellationToken.None);
        await Reader().TestAsync(Scope("/sitemap.xml", WebsiteReadMode.Sitemap), CancellationToken.None);

        _site.Paths.Should().Equal("/", "/sitemap.xml");
    }

    private WebsiteReader Reader() => new(new WebsiteClient(_site, new WebsiteRequestPacer(_time), _time), Options.Create(_options), _time);

    private Task<WebsiteReadResult> ReadAsync(string path, WebsiteReadMode mode = WebsiteReadMode.StartUrl, params string[] stored)
        => Reader().ReadAsync(Scope(path, mode), stored.ToHashSet(StringComparer.OrdinalIgnoreCase), CancellationToken.None);

    private async Task<WebsiteFailureKind> FailureAsync(string path, WebsiteReadMode mode = WebsiteReadMode.StartUrl)
    {
        var read = () => ReadAsync(path, mode);

        return (await read.Should().ThrowAsync<WebsiteRequestException>()).Which.Kind;
    }

    private static HttpResponseMessage Index(params string[] sitemaps)
        => FakeSite.Text($"<sitemapindex>{string.Concat(sitemaps.Select(x => $"<sitemap><loc>{x}</loc></sitemap>"))}</sitemapindex>", "application/xml");

    private static WebsiteScope Scope(string path, WebsiteReadMode mode) => new(new Uri(FakeSite.Origin + path), mode);
}
