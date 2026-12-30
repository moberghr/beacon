using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.KnowledgeSources.Websites;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources.Websites;

/// <summary>
/// The one way an address a site names becomes a request: https, the default port, exactly the source's host, no user info.
/// </summary>
[TestFixture]
public class WebsiteAddressTests
{
    private static readonly Uri Page = new("https://docs.example.com/guide/start");

    [TestCase("next", "https://docs.example.com/guide/next")]
    [TestCase("/a?b=1#part", "https://docs.example.com/a?b=1")]
    [TestCase("http://docs.example.com/a", "https://docs.example.com/a")]
    [TestCase("//DOCS.example.com/a", "https://docs.example.com/a")]
    [TestCase("  ../up  ", "https://docs.example.com/up")]
    public void AnAddressOnTheSameHost_IsRequestedOverHttps(string reference, string expected)
    {
        WebsiteAddress.Resolve(Page, reference)!.AbsoluteUri.Should().Be(expected);
    }

    [TestCase(null)]
    [TestCase("  ")]
    [TestCase("https://example.com/a", Description = "the parent domain")]
    [TestCase("https://api.docs.example.com/a", Description = "a host below")]
    [TestCase("https://docs.example.com.evil.test/a")]
    [TestCase("https://docs.example.com@evil.test/a")]
    [TestCase("https://user:pass@docs.example.com/a")]
    [TestCase("https://docs.example.com:8443/a")]
    [TestCase("//evil.test/a")]
    [TestCase("\\\\evil.test\\a")]
    [TestCase("http://169.254.169.254/latest/meta-data")]
    [TestCase("ftp://docs.example.com/a")]
    [TestCase("file:///etc/passwd")]
    [TestCase("javascript:alert(1)")]
    [TestCase("data:text/html,x")]
    [TestCase("mailto:ops@example.com")]
    public void AnythingElse_IsNoAddressToRequest(string? reference)
    {
        WebsiteAddress.Resolve(Page, reference).Should().BeNull();
    }

    [Test]
    public void AnAddressOverTheLinkColumn_IsNotRequested()
    {
        WebsiteAddress.Resolve(Page, "/" + new string('a', WebsiteAddress.MaxLength)).Should().BeNull();
    }

    [TestCase("https://docs.example.com/", "docs.example.com")]
    [TestCase("https://docs.example.com/guide/", "docs.example.com/guide")]
    [TestCase("https://docs.example.com/guide?page=2", "docs.example.com/guide?page=2")]
    public void APagesPath_IsItsHostPathAndQuery(string address, string expected)
    {
        WebsiteAddress.PathOf(new Uri(address)).Should().Be(expected);
    }

    [Test]
    public void TwoLongAddressesWithTheSameStart_KeepDifferentPathsThatFitTheColumn()
    {
        var start = "https://docs.example.com/" + new string('a', ProjectImportedDocument.MaxPathLength);

        var one = WebsiteAddress.PathOf(new Uri(start + "1"));
        var two = WebsiteAddress.PathOf(new Uri(start + "2"));

        one.Should().HaveLength(ProjectImportedDocument.MaxPathLength).And.NotBe(two);
    }

    [TestCase("https://docs.example.com/", "https://docs.example.com/anything", true)]
    [TestCase("https://docs.example.com/guide", "https://docs.example.com/guide/a", true)]
    [TestCase("https://docs.example.com/guide/", "https://docs.example.com/guide", true)]
    [TestCase("https://docs.example.com/guide", "https://docs.example.com/guidelines", false)]
    [TestCase("https://docs.example.com/guide/index.html", "https://docs.example.com/guide/a", true)]
    [TestCase("https://docs.example.com/guide/index.html", "https://docs.example.com/other", false)]
    [TestCase("https://docs.example.com/v1.2", "https://docs.example.com/other", false)]
    [TestCase("https://docs.example.com/", "https://example.com/", false)]
    public void AStartAddress_CoversWhatIsBelowIt(string start, string address, bool expected)
    {
        WebsiteAddress.IsBelow(new Uri(start), new Uri(address)).Should().Be(expected);
    }

    [TestCase("https://docs.example.com/a.PDF", true)]
    [TestCase("https://docs.example.com/a.png", true)]
    [TestCase("https://docs.example.com/a.html", false)]
    [TestCase("https://docs.example.com/v1.2", false)]
    public void AFile_IsNoPage(string address, bool expected)
    {
        WebsiteAddress.IsFile(new Uri(address)).Should().Be(expected);
    }
}
