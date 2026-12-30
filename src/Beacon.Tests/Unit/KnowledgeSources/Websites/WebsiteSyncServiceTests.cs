using System.Net;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Websites;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostDocs;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources.Websites;

/// <summary>
/// A website source's syncs through the real reader, client and <see cref="ImportedDocumentWriter"/>, over a site and tables
/// in memory: pages become documents with their link, pages that disappear are archived only by a complete listing that does
/// not look wrong, and neither a log nor a result names an address.
/// </summary>
[TestFixture]
public class WebsiteSyncServiceTests
{
    private const int ProjectId = 4;
    private const int SourceId = 12;
    private const string Host = "docs.example.com";

    private static readonly DateTime Start = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private DocsStore _store = null!;
    private FakeSite _site = null!;
    private FakeTimeProvider _time = null!;
    private KnowledgeSourceOptions _options = null!;
    private LogRecorder _logs = null!;

    private ProjectKnowledgeSource Source => _store.ListFor<ProjectKnowledgeSource>().Single();

    [SetUp]
    public void SetUp()
    {
        _store = new DocsStore();
        _store.ListFor<ProjectKnowledgeSource>().Add(new ProjectKnowledgeSource
        {
            Id = SourceId,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Website,
            Name = "Help pages",
            BaseUrl = FakeSite.Origin + "/",
            WebsiteMode = WebsiteReadMode.StartUrl
        });
        _site = new FakeSite();
        _time = new FakeTimeProvider(new DateTimeOffset(Start));
        _options = new KnowledgeSourceOptions { AllowedHosts = [Host], Website = { Enabled = true, RequestIntervalMilliseconds = 0 } };
        _logs = new LogRecorder();
    }

    [TearDown]
    public void TearDown()
    {
        _site.Dispose();
        _logs.Dispose();
    }

    [Test]
    public async Task APage_BecomesADocument_WithItsTextTitleAndLink()
    {
        _site.Page("/", "<h1>Fees</h1><p>A fee is charged monthly.</p><a href=/a>A</a>").Page("/a", "<p>Second page.</p>");

        var result = await SyncAsync();

        result.Code.Should().Be(KnowledgeSourceSyncCodes.Synced);
        result.Added.Should().Be(2);
        result.IsPartial.Should().BeFalse();
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Complete);
        result.CursorMoved.Should().BeTrue();
        var document = _store.Documents.Single(x => x.Path == Host);
        document.SourceKey.Should().Be("website:12");
        document.KnowledgeSourceId.Should().Be(SourceId);
        document.Title.Should().Be("Fees");
        document.Content.Should().StartWith("# Fees\n\nA fee is charged monthly.");
        document.SourceUrl.Should().Be(FakeSite.Origin + "/");
        document.FrontmatterJson.Should().BeNull();
        _store.Chunks.Should().Contain(x => x.ImportedDocumentId == document.Id);
        Source.LastSyncedTime.Should().Be(Start);
        Source.LastFullPassTime.Should().Be(Start);
    }

    [Test]
    public async Task APageThatDisappears_IsArchived_AndAnUnchangedOneIsNotRewritten()
    {
        _site.Page("/", "<p>Start.</p><a href=/a>A</a><a href=/b>B</a>").Page("/a", "<p>One.</p>").Page("/b", "<p>Two.</p>");
        await SyncAsync();

        _time.Advance(TimeSpan.FromDays(1));
        _site.Page("/", "<p>Start.</p><a href=/a>A</a>").Status("/b", HttpStatusCode.NotFound);
        var result = await SyncAsync();

        result.Removed.Should().Be(1);
        result.Unchanged.Should().Be(1);
        Live().Should().BeEquivalentTo(Host, $"{Host}/a");
    }

    [Test]
    public async Task WhileAPageCannotBeRead_NothingUnlistedIsArchived_AndTheSyncIsPartial()
    {
        _site.Page("/", "<p>Start.</p><a href=/a>A</a>").Page("/a", "<p>One.</p><a href=/b>B</a>").Page("/b", "<p>Two.</p>");
        await SyncAsync();

        _time.Advance(TimeSpan.FromDays(1));
        _site.Status("/a", HttpStatusCode.InternalServerError);
        var result = await SyncAsync();

        result.Removed.Should().Be(0);
        result.ResultCode.Should().Be(KnowledgeSourceSyncCodes.SyncedPartial);
        result.UnverifiedPages.Should().Be(1);
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Incomplete);
        result.FullPassReason.Should().Be("pages_unread");
        result.ListingStopCode.Should().Be("pages_unread");
        Live().Should().BeEquivalentTo(Host, $"{Host}/a", $"{Host}/b");
        Source.LastFullPassTime.Should().Be(Start, "an incomplete pass is not a full pass");
    }

    [Test]
    public async Task ASiteThatLosesMostOfItsPages_LosesNoDocument()
    {
        var links = Enumerable.Range(0, 20).Select(x => $"/p{x}").ToList();
        foreach (var link in links)
        {
            _site.Page(link, $"<p>Page {link}.</p>");
        }

        _site.Page("/", "<p>Start.</p>" + string.Concat(links.Select(x => $"<a href={x}>x</a>")));
        await SyncAsync();

        _time.Advance(TimeSpan.FromDays(1));
        _site.Page("/", "<p>Down for maintenance.</p>");
        var result = await SyncAsync();

        result.Removed.Should().Be(0);
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Suspect);
        result.FullPassReason.Should().Be(KnowledgeSourceSyncCodes.PageListingShrunk);
        result.ResultCode.Should().Be(KnowledgeSourceSyncCodes.SyncedPartial);
        Live().Should().HaveCount(21);
    }

    [Test]
    public async Task ASiteThatGivesNoPage_LosesNoDocument()
    {
        _site.Page("/", "<p>Start.</p>");
        await SyncAsync();

        _time.Advance(TimeSpan.FromDays(1));
        _site.Answer("/", () => FakeSite.Html("<meta name=robots content=noindex><p>Start.</p>"));
        var result = await SyncAsync();

        result.FullPassReason.Should().Be(KnowledgeSourceSyncCodes.PageListingEmpty);
        Live().Should().Equal(Host);
    }

    [Test]
    public async Task APageThatStartsToAskForASignIn_OrThatRobotsTxtDisallows_IsArchived()
    {
        _site.Page("/", "<p>Start.</p><a href=/a>A</a><a href=/b>B</a>").Page("/a", "<p>One.</p>").Page("/b", "<p>Two.</p>");
        await SyncAsync();

        _time.Advance(TimeSpan.FromDays(1));
        _site.Status("/a", HttpStatusCode.Unauthorized).Robots("User-agent: *\nDisallow: /b");
        var result = await SyncAsync();

        result.RestrictedPages.Should().Be(1);
        result.ExcludedByRobotsPages.Should().Be(1);
        Live().Should().Equal(Host);
    }

    [Test]
    public async Task AfterTheAddressChanged_TheDocumentsOutsideIt_AreArchived()
    {
        _site.Page("/", "<p>Start.</p><a href=/guide>G</a>").Page("/guide", "<p>Guide.</p>");
        await SyncAsync();

        _time.Advance(TimeSpan.FromDays(1));
        Source.BaseUrl = FakeSite.Origin + "/guide";
        await SyncAsync();

        Live().Should().Equal($"{Host}/guide");
    }

    [Test]
    public async Task AFailedFirstRequest_Throws_MovesNoCursor_AndNamesNoAddress()
    {
        _site.Fail("/robots.txt", new HttpRequestException(HttpRequestError.ConnectionError, $"{Host} refused"));

        var sync = () => SyncAsync();

        await sync.Should().ThrowAsync<WebsiteRequestException>();
        Source.LastSyncedTime.Should().BeNull();
        _logs.Entries.Should().ContainSingle();
        _logs.Contains("example.com").Should().BeFalse();
    }

    [Test]
    public async Task NoLogLine_NamesAnAddressTitleOrText()
    {
        _site.Page("/", "<h1>Confidential title</h1><p>Page words.</p><a href=/a>A</a>").Status("/a", HttpStatusCode.InternalServerError);

        await SyncAsync();

        _logs.Entries.Should().NotBeEmpty();
        _logs.Contains("example.com").Should().BeFalse();
        _logs.Contains("Confidential").Should().BeFalse();
        _logs.Contains("Page words").Should().BeFalse();
    }

    [TestCase("lock_off", KnowledgeSourceSyncCodes.FeatureOff)]
    [TestCase("disabled", KnowledgeSourceSyncCodes.Disabled)]
    [TestCase("other_type", KnowledgeSourceSyncCodes.NotFound)]
    public async Task ASourceThatCannotSync_ReachesNoSite(string state, string code)
    {
        switch (state)
        {
            case "lock_off":
                _options.Website.Enabled = false;
                _options.Enabled = true;
                break;
            case "disabled":
                Source.DisabledTime = Start;
                break;
            case "other_type":
                Source.Type = KnowledgeSourceType.Confluence;
                break;
        }

        (await SyncAsync()).Code.Should().Be(code);

        _site.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task AHostTakenOffTheList_IsNotReached()
    {
        _options.AllowedHosts = ["other.example.com"];

        var sync = () => SyncAsync();

        await sync.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.NotListedMessage);
        _site.Requests.Should().BeEmpty();
    }

    private List<string> Live() => _store.Documents
        .Where(x => x.ArchivedTime == null)
        .Select(x => x.Path)
        .ToList();

    private async Task<KnowledgeSourceSyncResult> SyncAsync()
    {
        var factory = _store.Factory().Object;
        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetEffectiveSettingsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpSettingsData { DocChunkWindowSentences = 5, DocChunkOverlapSentences = 1 });
        var options = Options.Create(_options);

        return await new WebsiteSyncService(
                factory,
                new KnowledgeSourceHostPolicy(options),
                new WebsiteReader(new WebsiteClient(_site, new WebsiteRequestPacer(_time), _time), options, _time),
                new ImportedDocumentWriter(factory, settings.Object, new RecordingSecurityAudit(), NullLogger<ImportedDocumentWriter>.Instance, Mock.Of<IDocChunkIndexingService>()),
                options,
                _time,
                _logs.For<WebsiteSyncService>())
            .SyncAsync(SourceId, CancellationToken.None);
    }
}
