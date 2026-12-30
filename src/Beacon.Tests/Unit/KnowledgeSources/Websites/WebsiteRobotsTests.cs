using Beacon.Core.KnowledgeSources.Websites;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources.Websites;

/// <summary>robots.txt as RFC 9309 reads it: which group applies, which rule wins, and how paths are compared.</summary>
[TestFixture]
public class WebsiteRobotsTests
{
    [TestCase("User-agent: *\nDisallow: /", "/a", false)]
    [TestCase("User-agent: *\nDisallow:", "/a", true)]
    [TestCase("", "/a", true)]
    [TestCase("Disallow: /", "/a", true, Description = "a rule before any group names nobody")]
    [TestCase("User-agent: *\nDisallow: /private", "/private-notes", false)]
    [TestCase("User-agent: *\nDisallow: /private/", "/private", true)]
    [TestCase("User-agent: *\nDisallow: /a\nAllow: /a/public", "/a/public/x", true)]
    [TestCase("User-agent: *\nAllow: /a\nDisallow: /a", "/a", true, Description = "an equal rule allows")]
    [TestCase("User-agent: *\nDisallow: /*.php$", "/x/index.php", false)]
    [TestCase("User-agent: *\nDisallow: /*.php$", "/index.php5", true)]
    [TestCase("User-agent: *\nDisallow: /*?sort=", "/list?sort=name", false)]
    [TestCase("User-agent: *\nDisallow: /a*b*c", "/a-b-x", true)]
    [TestCase("User-agent: *\nDisallow: /%7euser", "/~user", false)]
    [TestCase("User-agent: *\nDisallow: /\u0161kola", "/%c5%a1kola", false)]
    [TestCase("User-agent: * # all\r\nDisallow: /a # not this\r\n", "/a", false)]
    [TestCase("\uFEFFuser-agent:*\ndisallow:/a", "/a", false)]
    [TestCase("User-agent: *\nDisallow: private", "/private", false)]
    public void TheLongestMatchingRule_Decides(string text, string path, bool allowed)
    {
        WebsiteRobots.Parse(text).Allows(Address(path)).Should().Be(allowed);
    }

    [Test]
    public void AGroupThatNamesBeacon_ReplacesTheOneForEveryCrawler()
    {
        var robots = WebsiteRobots.Parse("User-agent: *\nDisallow: /\nCrawl-delay: 9\n\nUser-agent: otherbot\nUser-agent: beacondocs/2.0\nDisallow: /own\nSitemap: x\nCrawl-delay: 2");

        robots.Allows(Address("/a")).Should().BeTrue();
        robots.Allows(Address("/own")).Should().BeFalse();
        robots.CrawlDelay.Should().Be(TimeSpan.FromSeconds(2));
    }

    [Test]
    public void AGroupForAnotherCrawler_SaysNothingToBeacon()
    {
        var robots = WebsiteRobots.Parse("User-agent: BeaconDocsArchive\nDisallow: /\n\nUser-agent: otherbot\nDisallow: /\nCrawl-delay: 5");

        robots.Allows(Address("/a")).Should().BeTrue();
        robots.CrawlDelay.Should().BeNull();
    }

    [Test]
    public void GroupsWithTheSameName_AreReadAsOne()
    {
        var robots = WebsiteRobots.Parse("User-agent: *\nDisallow: /a\n\nUser-agent: x\nDisallow: /c\n\nUser-agent: *\nDisallow: /b");

        robots.Allows(Address("/a")).Should().BeFalse();
        robots.Allows(Address("/b")).Should().BeFalse();
        robots.Allows(Address("/c")).Should().BeTrue();
    }

    [TestCase("0.5", 0.5)]
    [TestCase("99999999999999999999", 86400d)]
    [TestCase("-1", null)]
    [TestCase("soon", null)]
    [TestCase("NaN", null)]
    [TestCase("-Infinity", null)]
    [TestCase("Infinity", null)]
    public void CrawlDelay_IsReadAsSeconds_AndBounded(string value, double? seconds)
    {
        var robots = WebsiteRobots.Parse($"User-agent: *\nCrawl-delay: {value}");

        (robots.CrawlDelay?.TotalSeconds).Should().Be(seconds);
    }

    [Test]
    [CancelAfter(10_000)]
    public void ALongRule_IsMatchedInLinearTime()
    {
        var robots = WebsiteRobots.Parse("User-agent: *\nDisallow: /" + string.Concat(Enumerable.Repeat("*a", 5_000)) + "b$");

        robots.Allows(Address("/" + new string('a', 900))).Should().BeTrue();
    }

    private static Uri Address(string path) => new(FakeSite.Origin + path);
}
