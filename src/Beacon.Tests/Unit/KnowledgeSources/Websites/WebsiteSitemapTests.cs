using System.Text;
using Beacon.Core.KnowledgeSources.Websites;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources.Websites;

[TestFixture]
public class WebsiteSitemapTests
{
    [Test]
    public void APageList_GivesEachPageAndItsTime_NotTheAddressesOfItsImages()
    {
        var sitemap = Parse("""
            <?xml version="1.0"?>
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:image="http://www.google.com/schemas/sitemap-image/1.1">
              <url><loc> https://docs.example.com/a?x=1&amp;y=2 </loc><lastmod>2026-11-02T10:00:00+02:00</lastmod>
                <image:image><image:loc>https://docs.example.com/a.png</image:loc></image:image></url>
              <url><loc><![CDATA[https://docs.example.com/b]]></loc><lastmod>yesterday</lastmod></url>
              <url><priority>1</priority></url>
            </urlset>
            """);

        sitemap.Pages.Should().Equal(
            new WebsiteSitemapEntry("https://docs.example.com/a?x=1&y=2", new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc)),
            new WebsiteSitemapEntry("https://docs.example.com/b", null));
        sitemap.Sitemaps.Should().BeEmpty();
        sitemap.IsCut.Should().BeFalse();
    }

    [Test]
    public void AnIndex_GivesTheSitemapsItNames()
    {
        var sitemap = Parse("<sitemapindex><sitemap><loc>https://docs.example.com/s1.xml</loc></sitemap></sitemapindex>");

        sitemap.Sitemaps.Should().Equal("https://docs.example.com/s1.xml");
        sitemap.Pages.Should().BeEmpty();
    }

    [Test]
    public void MoreEntriesThanAskedFor_AreCut()
    {
        var sitemap = WebsiteSitemap.Parse("<urlset><url><loc>a</loc></url><url><loc>b</loc></url></urlset>"u8.ToArray(), 1);

        sitemap.Pages.Should().ContainSingle();
        sitemap.IsCut.Should().BeTrue();
    }

    [TestCase("")]
    [TestCase("<html><body>Not found</body></html>")]
    [TestCase("<urlset><url><loc>a</loc></url>")]
    [TestCase("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><urlset><url><loc>&e;</loc></url></urlset>")]
    public void AnythingElse_IsRefused_ADocumentTypeIncluded(string content)
    {
        var parse = () => Parse(content);

        parse.Should().Throw<WebsiteRequestException>().Which.Kind.Should().Be(WebsiteFailureKind.Malformed);
    }

    private static WebsiteSitemap Parse(string content) => WebsiteSitemap.Parse(Encoding.UTF8.GetBytes(content), 100);
}
