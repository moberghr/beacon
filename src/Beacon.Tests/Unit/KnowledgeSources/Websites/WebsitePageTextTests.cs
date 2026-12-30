using System.Text;
using Beacon.Core.KnowledgeSources.Websites;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources.Websites;

/// <summary>What is kept of a page: its content as Markdown, without what surrounds it, and nothing of it as markup.</summary>
[TestFixture]
public class WebsitePageTextTests
{
    private static readonly Uri Address = new("https://docs.example.com/guide/start");

    [Test]
    public void ThePagesMainPart_IsKept_WithoutNavigationBannersFootersScriptsAndHiddenParts()
    {
        var page = Read("""
            <!doctype html><html><head><title>Fees | Docs</title><style>p{color:red}</style></head><body>
            <header>Banner</header><nav>Menu</nav>
            <main>
              <h1>Fees</h1><nav>On this page</nav>
              <p>A fee is <b>charged</b> monthly.</p>
              <script>var x = "<p>script</p>";</script>
              <div hidden>Hidden one</div><div style="display: none">Hidden two</div><span aria-hidden="true">Hidden three</span>
              <button>Copy</button>
            </main>
            <aside>Related</aside><footer>Imprint</footer></body></html>
            """);

        page.Title.Should().Be("Fees");
        page.Markdown.Should().Be("# Fees\n\nA fee is charged monthly.");
    }

    [Test]
    public void WithoutAMainPart_TheOneArticleIsKept_ElseTheBody()
    {
        Read("<body><p>Teaser</p><article><header>Intro</header><p>Text</p></article></body>").Markdown.Should().Be("Intro\n\nText");
        Read("<body><header>Banner</header><div role=navigation>Menu</div><p>One</p><article>Two</article><article>Three</article></body>")
            .Markdown.Should().Be("One\n\nTwo\n\nThree");
    }

    [Test]
    public void Lists_Tables_AndCode_KeepTheirForm()
    {
        var page = Read(
            "<main><ul><li>One<ul><li>Inner</li></ul></li><li>Two</li></ul><ol><li>First</li><li>Second</li></ol>"
            + "<table><caption>Rates</caption><tr><th>Plan</th><th>Fee</th></tr><tr><td>Basic | small</td><td>1</td></tr></table>"
            + "<pre><code>a  &lt; b\n  ```</code></pre></main>");

        page.Markdown.Should().Contain("- One\n  - Inner\n- Two")
            .And.Contain("1. First\n2. Second")
            .And.Contain("Rates")
            .And.Contain("| Plan | Fee |\n| --- | --- |")
            .And.Contain("Basic \\| small")
            .And.Contain("````\na  < b\n  ```\n````");
    }

    [Test]
    public void MarkupTypedAsText_StaysText()
    {
        var page = Read("<main><p>&lt;img src=x onerror=alert(1)&gt; [a](javascript:alert(1)) ![b](https://evil.test/x.png)</p></main>");

        page.Markdown.Should().NotMatchRegex(@"(?<!\\)<img").And.NotMatchRegex(@"(?<!\\)\[a\]").And.NotMatchRegex(@"(?<!\\)!\[b\]");
    }

    [Test]
    public void Links_AreResolvedAgainstTheBase_WithoutThoseNotToBeFollowed()
    {
        var page = Read("""
            <head><base href="/v2/"></head><nav><a href="a">A</a></nav>
            <a href="#part">Part</a><a href="mailto:x@example.com">Mail</a><a rel="ugc nofollow" href="b">B</a><a href="https://other.example.com/">C</a>
            """);

        page.Links.Should().Equal("https://docs.example.com/v2/a", "https://other.example.com/");
    }

    [TestCase("<meta name=robots content='noindex, follow'>", null, true, false)]
    [TestCase("<meta name=ROBOTS content=NONE>", null, true, true)]
    [TestCase("<meta name=beacondocs content=nofollow>", null, false, true)]
    [TestCase("<meta name=googlebot content=noindex>", null, false, false)]
    [TestCase("", "noindex", true, false)]
    [TestCase("", "googlebot: noindex", false, false)]
    [TestCase("", "BeaconDocs: noindex, nofollow", true, true)]
    [TestCase("", "unavailable_after: 25 Jun 2030 15:00:00 PST", false, false)]
    public void ThePagesOwnWishes_AreRead(string head, string? header, bool noIndex, bool noFollow)
    {
        var page = WebsitePageText.Read(Encoding.UTF8.GetBytes($"<head>{head}</head><p>Text</p>"), null, Address, header == null ? null : [header]);

        page.NoIndex.Should().Be(noIndex);
        page.NoFollow.Should().Be(noFollow);
    }

    [Test]
    public void TheCharset_ComesFromTheAnswer_ThenThePage()
    {
        var bytes = Encoding.Latin1.GetBytes("<head><meta charset=\"iso-8859-1\"></head><p>caf\u00e9</p>");

        WebsitePageText.Read(bytes, null, Address).Markdown.Should().Be("caf\u00e9");
        WebsitePageText.Read(bytes, "iso-8859-1", Address).Markdown.Should().Be("caf\u00e9");
        WebsitePageText.Read(Encoding.UTF8.GetBytes("<p>caf\u00e9</p>"), "no-such-charset", Address).Markdown.Should().Be("caf\u00e9");
    }

    [Test]
    public void ATitle_FallsBackToTheTitleElement_ThenToThePath_AndFitsItsColumn()
    {
        Read("<title>Plain &amp; simple</title><p>Text</p>").Title.Should().Be("Plain & simple");
        Read("<p>Text</p>").Title.Should().Be("docs.example.com/guide/start");
        Read($"<h1>{new string('t', 900)}</h1>").Title.Should().HaveLength(500);
    }

    [TestCase("")]
    [TestCase("<html><body><div id=root></div><script src=app.js></script></body></html>")]
    public void APageWithoutText_GivesNone(string html)
    {
        Read(html).Markdown.Should().BeEmpty();
    }

    // Nesting, unclosed tags and attributes without an end are what slow or recursive parsers fall over.
    [TestCase("<div>", 200_000)]
    [TestCase("<table><tr><td>", 60_000)]
    [TestCase("<ul><li>", 60_000)]
    [TestCase("<main><article>", 100_000)]
    [TestCase("</p>", 400_000)]
    [TestCase("<div></p></b>", 100_000)]
    [TestCase("<script>", 200_000)]
    [TestCase("<title", 500_000)]
    [TestCase("<!--", 500_000)]
    [TestCase("<a href=", 400_000)]
    [TestCase("<pre>", 100_000)]
    [TestCase("<", 4_000_000)]
    [TestCase("&", 4_000_000)]
    [TestCase("`", 4_000_000)]
    [TestCase("[", 2_000_000)]
    [TestCase("\"<a '", 500_000)]
    public void AHostilePage_IsReadOrRefused_WithinSeconds(string part, int times)
    {
        var html = string.Concat(Enumerable.Repeat(part, times)) + "x";

        var read = Task.Run(() =>
        {
            try
            {
                return Read(html).Title.Length <= 500;
            }
            catch (WebsiteRequestException ex)
            {
                return ex.Kind == WebsiteFailureKind.Unreadable;
            }
        });

        read.Wait(TimeSpan.FromSeconds(20)).Should().BeTrue("a page's size bounds the time to read it");
        read.Result.Should().BeTrue();
    }

    [Test]
    public void ControlCharacters_AndHalvesOfCharacters_NeverReachTheText()
    {
        var page = Read("<main><p>a\u0000b\u0007c&#xD800;d&#0;</p><pre>x\u0000y</pre></main>");

        page.Markdown.Should().NotContainAny("\u0000", "\u0007");
        page.Markdown.Any(char.IsSurrogate).Should().BeFalse();
    }

    [Test]
    public void Links_AreKeptOnce_WithinALengthAndANumber_WhateverTheBase()
    {
        var links = string.Concat(Enumerable.Range(0, WebsitePageText.MaxLinks + 10).Select(x => $"<a href=p{x}>x</a><a href=p{x}>x</a>"));

        var many = Read($"<base href=/docs/>{links}");
        many.Links.Should().HaveCount(WebsitePageText.MaxLinks).And.OnlyHaveUniqueItems();
        many.Links[0].Should().Be("https://docs.example.com/docs/p0");
        many.HasMoreLinks.Should().BeTrue();

        Read($"<base href='/{new string('a', 60_000)}/'><a href=b>x</a>").Links.Should().Equal("https://docs.example.com/guide/b");
        Read($"<base href='/{new string('a', WebsiteAddress.MaxLength - 10)}/'><a href=b>x</a>").Links.Should().BeEmpty("the address would be too long");
    }

    [Test]
    public void PreformattedTextInAList_IsNotIndentedWhereItIsBlank_AndNeverGrowsPastTheLimit()
    {
        Read("<main><ul><li>One<pre>a\n\nb</pre></li></ul></main>").Markdown.Should().Contain("  a\n\n  b");

        var nested = string.Concat(Enumerable.Repeat("<ol><li>", 7)) + "<pre>" + string.Concat(Enumerable.Repeat("a\n", 1_000_000)) + "</pre>";
        var read = () => Read($"<main>{nested}</main>");

        read.Should().Throw<WebsiteRequestException>().Which.Kind.Should().Be(WebsiteFailureKind.Unreadable);
    }

    private static WebsitePageText Read(string html) => WebsitePageText.Read(Encoding.UTF8.GetBytes(html), null, Address);
}
