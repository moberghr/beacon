using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Websites;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// One sync of a Confluence knowledge source: the changed pages become the project's imported documents (one partial set,
/// source key <c>confluence:{id}</c>, path = page id), restricted pages are left out, counted and removed, the cursor moves
/// only after a successful write (to the start time, or to the newest page of an incomplete listing), and only a complete,
/// trusted daily page listing removes the documents whose page is gone and imports the listed pages without a document. The task runs it as its requester after checking again
/// that they may curate the project and hold DataSourceAdmin; nothing reaches the site otherwise.
/// </summary>
[TestFixture]
public class KnowledgeSourceSyncServiceTests
{
    private const int ProjectId = 4;
    private const int SourceId = 12;
    private const int TaskId = 41;
    private const string SourceKey = "confluence:12";
    private const string SiteUrl = "https://acme.atlassian.net";
    private const string Encrypted = "encrypted-credentials";
    private const string Email = "ops@acme.test";
    private const string ApiToken = "token-secret-1";

    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime LastSync = Now.AddHours(-6);
    private static readonly DateTime RecentFullPass = Now.AddHours(-12);

    private ProjectAccessWorld _world = null!;
    private List<ProjectKnowledgeSource> _sources = null!;
    private List<ProjectImportedDocument> _documents = null!;
    private FakeConfluenceClient _client = null!;
    private List<ImportedDocumentSet> _written = null!;
    private Mock<IImportedDocumentWriter> _writer = null!;
    private Mock<IEncryptionService> _encryption = null!;
    private KnowledgeSourceOptions _options = null!;
    private FakeTimeProvider _time = null!;
    private FakeWebsiteSync _websites = null!;
    private LogRecorder _logs = null!;
    private Mock<IBackgroundTaskHeartbeat> _heartbeat = null!;

    private ProjectKnowledgeSource Stored => _sources.Single();

    [SetUp]
    public void SetUp()
    {
        _world = new ProjectAccessWorld();
        _world.Project(ProjectId, requiresMembership: true);
        _world.Users.Add(new BeaconUser { Id = 1, ExternalId = "ext-root", UserName = "root", IsEnabled = true, IsSuperAdmin = true });
        _world.FunctionalUser(3, "ext-curator", RoleService.RoleLevels.Editor, BeaconPermissions.DataSourceAdmin);
        _world.Member(ProjectId, 3, ProjectRole.ProjectAdmin);
        _world.User(5, "ext-member");
        _world.Member(ProjectId, 5, ProjectRole.ProjectAdmin);
        _world.FunctionalUser(6, "ext-editor", RoleService.RoleLevels.Editor, BeaconPermissions.DataSourceAdmin);
        _world.Member(ProjectId, 6, ProjectRole.Editor);
        _sources = [Source()];
        _documents = [];
        _world.Serve(_sources);
        _world.Serve(_documents);
        _world.Serve(new List<BackgroundTask>());

        _client = new FakeConfluenceClient();
        _written = [];
        _writer = new Mock<IImportedDocumentWriter>();
        _writer
            .Setup(x => x.WriteAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<ImportedDocumentSet>>(), It.IsAny<CancellationToken>()))
            .Callback((int _, IReadOnlyList<ImportedDocumentSet> sets, CancellationToken _) => _written.AddRange(sets))
            .ReturnsAsync((int _, IReadOnlyList<ImportedDocumentSet> sets, CancellationToken _) =>
                new ImportedDocumentWriteResult(sets.Sum(x => x.Documents.Count), 0, 0, sets.Sum(x => x.RemovePaths.Count), 0));
        _encryption = new Mock<IEncryptionService>();
        _encryption.Setup(x => x.Decrypt(Encrypted)).Returns($$"""{"email":"{{Email}}","apiToken":"{{ApiToken}}"}""");
        _options = new KnowledgeSourceOptions { Enabled = true };
        _time = new FakeTimeProvider(new DateTimeOffset(Now));
        _websites = new FakeWebsiteSync();
        _logs = new LogRecorder();
        _heartbeat = new Mock<IBackgroundTaskHeartbeat>();
        _heartbeat.Setup(x => x.BeatAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
    }

    [TearDown]
    public void TearDown() => _logs.Dispose();

    [Test]
    public async Task ChangedPages_AreImportedAsOnePartialSet_WithTheirSourceFieldsAndFrontmatter()
    {
        var modified = LastSync.AddHours(1);
        _client.Changed = new ConfluencePageListing(
            [Page("101", modified, version: 3, labels: ["zeta", "alpha"], ancestors: ["Home", "Payments"])],
            ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.Code.Should().Be(KnowledgeSourceSyncCodes.Synced);
        result.Added.Should().Be(1);
        result.ListingComplete.Should().BeTrue();
        result.FullPass.Should().Be(KnowledgeSourceFullPass.NotDue);
        _writer.Verify(x => x.WriteAsync(ProjectId, It.IsAny<IReadOnlyList<ImportedDocumentSet>>(), It.IsAny<CancellationToken>()), Times.Once);
        var set = _written.Single();
        set.SourceKey.Should().Be(SourceKey);
        set.Removal.Should().Be(ImportedDocumentRemoval.PartialSet);
        set.RemovePaths.Should().BeEmpty();
        var document = set.Documents.Single();
        document.Path.Should().Be("101");
        document.Title.Should().Be("Page 101");
        document.Content.Should().Be("Loans are paid monthly.");
        document.KnowledgeSourceId.Should().Be(SourceId);
        document.SourceUrl.Should().Be($"{SiteUrl}/wiki/spaces/ENG/pages/101/Page+101");
        document.SourceVersion.Should().Be("3");
        document.SourceModifiedTime.Should().Be(modified);
        document.FrontmatterJson.Should().Be("""{"spaceKey":"ENG","breadcrumb":["Home","Payments"],"labels":["alpha","zeta"]}""");
        _client.Calls.Should().Equal("changed");
        _client.SiteUrl.Should().Be(SiteUrl);
        _client.ModifiedSince.Should().Be(LastSync);
        _client.Credentials.Should().Be(new ConfluenceCredentials(Email, ApiToken));
        _client.Scope!.SpaceKeys.Should().Equal("ENG", "OPS");
        _client.Scope.Labels.Should().Equal("loans");
    }

    [Test]
    public async Task RestrictedPages_AreLeftOut_Counted_AndTheirDocumentsRemoved()
    {
        _client.Changed = new ConfluencePageListing(
            [Page("101", LastSync.AddHours(1)), Page("102", LastSync.AddHours(2), access: ConfluencePageAccess.Restricted)],
            ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        var set = _written.Single();
        set.Documents.Select(x => x.Path).Should().Equal("101");
        set.RemovePaths.Should().BeEquivalentTo(["102"]);
        result.RestrictedPages.Should().Be(1);
        result.WarningCount.Should().Be(1);
    }

    // The sync asks the writer to leave out a page whose chunks pass the budget, and reports what it left out: the run is
    // partial, the other pages are written and the cursor still moves.
    [Test]
    public async Task PagesTheWriterLeftOutForTheirChunks_AreCounted_AndTheSyncIsPartial()
    {
        _client.Changed = new ConfluencePageListing(
            [Page("101", LastSync.AddHours(1)), Page("102", LastSync.AddHours(2))],
            ConfluenceListingStop.Complete);
        _writer
            .Setup(x => x.WriteAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<ImportedDocumentSet>>(), It.IsAny<CancellationToken>()))
            .Callback((int _, IReadOnlyList<ImportedDocumentSet> sets, CancellationToken _) => _written.AddRange(sets))
            .ReturnsAsync(new ImportedDocumentWriteResult(1, 0, 0, 0, 1) { LeftOutForChunks = 1 });

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        _written.Single().LeaveOutOver.Should().Be(ImportedDocumentChunkBudget.Synced);
        result.Code.Should().Be(KnowledgeSourceSyncCodes.Synced);
        result.Added.Should().Be(1);
        result.OverChunkLimitPages.Should().Be(1);
        result.IsPartial.Should().BeTrue();
        result.ResultCode.Should().Be(KnowledgeSourceSyncCodes.SyncedPartial);
        result.WarningCount.Should().Be(1);
        result.CursorMoved.Should().BeTrue();
    }

    [Test]
    public async Task MarkupThatCannotBeConverted_IsKeptAsPlainText_AndCountedAsAWarning()
    {
        _client.Changed = new ConfluencePageListing(
            [Page("101", LastSync.AddHours(1), body: "<p>Unclosed <strong>bold</p><p>after</p>")],
            ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        _written.Single().Documents.Single().Content.Should().Be("Unclosed bold\n\nafter");
        result.PlainTextPages.Should().Be(1);
        result.WarningCount.Should().Be(1);
    }

    [Test]
    public async Task AWebUrlLongerThanTheColumn_IsStoredAsThePagesByIdLink()
    {
        var longUrl = $"{SiteUrl}/wiki/spaces/ENG/pages/101/{new string('a', ProjectImportedDocument.MaxSourceUrlLength)}";
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1)) with { WebUrl = longUrl }], ConfluenceListingStop.Complete);

        await Service().SyncAsync(SourceId, CancellationToken.None);

        _written.Single().Documents.Single().SourceUrl.Should().Be($"{SiteUrl}/wiki/pages/viewpage.action?pageId=101");
    }

    [Test]
    public async Task ACompleteChangedListing_MovesTheCursorToTheSyncsStartTime()
    {
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.CursorMoved.Should().BeTrue();
        Stored.LastSyncedTime.Should().Be(Now);
        Stored.LastFullPassTime.Should().Be(RecentFullPass);
    }

    [Test]
    public async Task AnIncompleteChangedListing_MovesTheCursorOnlyToTheNewestPageItReturned()
    {
        _client.Changed = new ConfluencePageListing(
            [Page("101", LastSync.AddHours(1)), Page("102", LastSync.AddHours(2))],
            ConfluenceListingStop.BudgetReached);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.ListingComplete.Should().BeFalse();
        result.CursorMoved.Should().BeTrue();
        Stored.LastSyncedTime.Should().Be(LastSync.AddHours(2));
    }

    [Test]
    public async Task AnIncompleteChangedListing_WithoutPages_LeavesTheCursor_AndStalls()
    {
        _client.Changed = new ConfluencePageListing([], ConfluenceListingStop.BudgetReached);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.Code.Should().Be(KnowledgeSourceSyncCodes.ListingStalled);
        result.CursorMoved.Should().BeFalse();
        result.CursorCode.Should().BeNull("nothing was to be written");
        Stored.LastSyncedTime.Should().Be(LastSync);
    }

    [Test]
    public async Task AnIncompleteChangedListing_WhosePagesAreOlderThanTheCursor_LeavesTheCursor_AndStalls()
    {
        _client.Changed = new ConfluencePageListing(
            [Page("101", LastSync.AddHours(-2)), Page("102", LastSync.AddHours(-1))],
            ConfluenceListingStop.NextLinkRepeated);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.Code.Should().Be(KnowledgeSourceSyncCodes.ListingStalled);
        result.ListingStop.Should().Be(ConfluenceListingStop.NextLinkRepeated);
        result.CursorMoved.Should().BeFalse();
        Stored.LastSyncedTime.Should().Be(LastSync, "the cursor never moves backwards");
        _written.Single().Documents.Select(x => x.Path).Should().Equal("101", "102");
        _logs.Entries.Should().Contain(x => x.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && x.FullText.Contains(ConfluenceListingStops.NextLinkRepeated, StringComparison.Ordinal));
    }

    [Test]
    public async Task AFirstSync_ReadsEveryPage_AndRunsTheFullPass()
    {
        Stored.LastSyncedTime = null;
        Stored.LastFullPassTime = null;
        _client.Changed = new ConfluencePageListing([Page("101", LastSync)], ConfluenceListingStop.Complete);
        _client.PageIds = new ConfluencePageIdListing([new ConfluencePageRef("101", ConfluencePageAccess.Readable)], ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        _client.ModifiedSince.Should().BeNull();
        _client.Calls.Should().Equal("changed", "page_ids");
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Complete);
        Stored.LastSyncedTime.Should().Be(Now);
        Stored.LastFullPassTime.Should().Be(Now);
    }

    [TestCase("changed_pages")]
    [TestCase("page_ids")]
    public async Task AFailedListing_Throws_WritesNothing_AndMovesNoCursor(string stage)
    {
        Stored.LastFullPassTime = Now.AddDays(-8);
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        if (stage == "changed_pages")
        {
            _client.ChangedFailure = new HttpRequestException("site down");
        }
        else
        {
            _client.PageIdsFailure = new HttpRequestException("site down");
        }

        var sync = () => Service().SyncAsync(SourceId, CancellationToken.None);

        await sync.Should().ThrowAsync<HttpRequestException>();
        _writer.Verify(x => x.WriteAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<ImportedDocumentSet>>(), It.IsAny<CancellationToken>()), Times.Never);
        Stored.LastSyncedTime.Should().Be(LastSync);
        Stored.LastFullPassTime.Should().Be(Now.AddDays(-8));
        _logs.Entries.Should().Contain(x => x.Message.Contains(stage, StringComparison.Ordinal));
        _logs.Entries.Should().NotContain(x => x.FullText.Contains("site down", StringComparison.Ordinal));
    }

    [Test]
    public async Task AFailedWrite_Throws_AndMovesNoCursor()
    {
        Stored.LastFullPassTime = Now.AddDays(-8);
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        _client.PageIds = new ConfluencePageIdListing([new ConfluencePageRef("101", ConfluencePageAccess.Readable)], ConfluenceListingStop.Complete);
        _writer
            .Setup(x => x.WriteAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<ImportedDocumentSet>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("save failed"));

        var sync = () => Service().SyncAsync(SourceId, CancellationToken.None);

        await sync.Should().ThrowAsync<InvalidOperationException>();
        Stored.LastSyncedTime.Should().Be(LastSync);
        Stored.LastFullPassTime.Should().Be(Now.AddDays(-8));
    }

    [Test]
    public async Task AWriteWhoseReindexDidNotComplete_StillSyncs_MovesTheCursor_AndSaysSo()
    {
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        _writer
            .Setup(x => x.WriteAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<ImportedDocumentSet>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImportedDocumentWriteResult(1, 0, 0, 0, 1) { ReindexFailed = true });

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.Code.Should().Be(KnowledgeSourceSyncCodes.Synced);
        result.Added.Should().Be(1);
        result.CursorMoved.Should().BeTrue();
        result.ReindexFailed.Should().BeTrue();
        Stored.LastSyncedTime.Should().Be(Now);
    }

    [Test]
    public async Task ACursorAnotherSyncMovedMeanwhile_IsNotOverwritten()
    {
        var other = Now.AddMinutes(-1);
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        _client.OnChanged = () => Stored.LastSyncedTime = other;

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.Code.Should().Be(KnowledgeSourceSyncCodes.Synced);
        result.CursorMoved.Should().BeFalse();
        result.CursorCode.Should().Be(KnowledgeSourceSyncCodes.CursorConflict);
        result.ResultCode.Should().Be(KnowledgeSourceSyncCodes.SyncedPartial);
        Stored.LastSyncedTime.Should().Be(other);
    }

    [Test]
    public async Task ACompletePageListing_RemovesTheGoneAndRestrictedPagesDocuments_AndSetsTheFullPassTime()
    {
        Stored.LastFullPassTime = Now.AddDays(-8);
        _documents.AddRange(
        [
            Document("101"),
            Document("102"),
            Document("500"),
            Document("900", sourceKey: "docs:dir:docs/wiki"),
            Document("501", projectId: ProjectId + 1)
        ]);
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1)), Page("700", LastSync.AddHours(2))], ConfluenceListingStop.Complete);
        _client.PageIds = new ConfluencePageIdListing(
            [
                new ConfluencePageRef("101", ConfluencePageAccess.Readable),
                new ConfluencePageRef("102", ConfluencePageAccess.Restricted),
                new ConfluencePageRef("300", ConfluencePageAccess.Restricted)
            ],
            ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        var set = _written.Single();
        set.Documents.Select(x => x.Path).Should().Equal(["101"], "a changed page the newer full listing does not hold is not imported");
        set.RemovePaths.Should().BeEquivalentTo(["102", "500"]);
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Complete);
        result.RestrictedPages.Should().Be(1, "a restricted page with no document and not in the changed listing is not counted");
        Stored.LastFullPassTime.Should().Be(Now);
        Stored.LastSyncedTime.Should().Be(Now);
    }

    [Test]
    public async Task AnIncompletePageListing_RemovesNothing_AndLeavesTheFullPassTime()
    {
        Stored.LastFullPassTime = Now.AddDays(-8);
        _documents.AddRange([Document("101"), Document("500")]);
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        _client.PageIds = new ConfluencePageIdListing([new ConfluencePageRef("101", ConfluencePageAccess.Readable), new ConfluencePageRef("600", ConfluencePageAccess.Restricted)], ConfluenceListingStop.BudgetReached);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        var set = _written.Single();
        set.Documents.Select(x => x.Path).Should().Equal("101");
        set.RemovePaths.Should().BeEmpty();
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Incomplete);
        result.FullPassReason.Should().Be(ConfluenceListingStops.BudgetReached);
        _client.Calls.Should().Equal("changed", "page_ids");
        Stored.LastFullPassTime.Should().Be(Now.AddDays(-8));
        Stored.LastSyncedTime.Should().Be(Now);
    }

    [Test]
    public void TheFullPass_RunsDaily_LessAnHourOfSlack()
    {
        KnowledgeSourceSyncService.FullPassInterval.Should().Be(TimeSpan.FromHours(23));
    }

    [TestCase(23, true)]
    [TestCase(22, false)]
    public async Task TheFullPass_IsDue_ADayLessAnHourAfterTheLastOne(int hoursAgo, bool due)
    {
        Stored.LastFullPassTime = Now.AddHours(-hoursAgo);
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        _client.PageIds = new ConfluencePageIdListing([new ConfluencePageRef("101", ConfluencePageAccess.Readable)], ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.FullPass.Should().Be(due ? KnowledgeSourceFullPass.Complete : KnowledgeSourceFullPass.NotDue);
        Stored.LastFullPassTime.Should().Be(due ? Now : Now.AddHours(-hoursAgo));
    }

    [Test]
    public async Task EveryListingOfASync_SharesOneRestrictionCache()
    {
        Stored.LastFullPassTime = null;
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        _client.PageIds = new ConfluencePageIdListing(
            [new ConfluencePageRef("101", ConfluencePageAccess.Readable), new ConfluencePageRef("201", ConfluencePageAccess.Readable)],
            ConfluenceListingStop.Complete);

        await Service().SyncAsync(SourceId, CancellationToken.None);

        _client.Calls.Should().Equal("changed", "page_ids", "by_id");
        _client.Caches.Should().HaveCount(3);
        _client.Caches
            .Distinct()
            .Should()
            .ContainSingle();
    }

    [Test]
    public async Task AnEmptyCompleteListing_WhileDocumentsAreStored_ArchivesNothing_AndIsSuspect()
    {
        Stored.LastFullPassTime = Now.AddDays(-2);
        _documents.AddRange([Document("101"), Document("102")]);
        _client.Changed = new ConfluencePageListing(
            [Page("103", LastSync.AddHours(1), access: ConfluencePageAccess.Restricted)],
            ConfluenceListingStop.Complete);
        _client.PageIds = new ConfluencePageIdListing([], ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        _written.Single().RemovePaths.Should().BeEquivalentTo(["103"], "a restriction the changed listing found still applies");
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Suspect);
        result.FullPassReason.Should().Be(KnowledgeSourceSyncCodes.PageListingEmpty);
        result.ResultCode.Should().Be(KnowledgeSourceSyncCodes.SyncedPartial);
        result.RestrictedPages.Should().Be(1);
        _client.Calls.Should().NotContain("by_id");
        Stored.LastFullPassTime.Should().Be(Now.AddDays(-2));
        Stored.LastSyncedTime.Should().Be(Now);
        _logs.Entries.Should().Contain(x => x.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && x.FullText.Contains(KnowledgeSourceSyncCodes.PageListingEmpty, StringComparison.Ordinal));
    }

    [TestCase(5, true)]
    [TestCase(6, false)]
    public async Task ACompleteListing_ThatWouldArchiveMoreThanHalfOfTheStoredDocuments_ArchivesNothing(int listed, bool suspect)
    {
        Stored.LastFullPassTime = Now.AddDays(-2);
        _documents.AddRange(Enumerable.Range(101, 12)
            .Select(x => Document(x.ToString(CultureInfo.InvariantCulture))));
        _client.PageIds = new ConfluencePageIdListing(
            Enumerable.Range(101, listed)
                .Select(x => new ConfluencePageRef(x.ToString(CultureInfo.InvariantCulture), ConfluencePageAccess.Readable))
                .ToList(),
            ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.FullPass.Should().Be(suspect ? KnowledgeSourceFullPass.Suspect : KnowledgeSourceFullPass.Complete);
        result.FullPassReason.Should().Be(suspect ? KnowledgeSourceSyncCodes.PageListingShrunk : null);
        _written.Single().RemovePaths.Should().HaveCount(suspect ? 0 : 12 - listed);
        Stored.LastFullPassTime.Should().Be(suspect ? Now.AddDays(-2) : Now);
    }

    [Test]
    public async Task AtTheFloor_ACompleteListingThatArchivesMostDocuments_IsTrusted()
    {
        Stored.LastFullPassTime = Now.AddDays(-2);
        _documents.AddRange(Enumerable.Range(101, KnowledgeSourceSyncService.SuspectListingFloor)
            .Select(x => Document(x.ToString(CultureInfo.InvariantCulture))));
        _client.PageIds = new ConfluencePageIdListing([new ConfluencePageRef("101", ConfluencePageAccess.Readable)], ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.FullPass.Should().Be(KnowledgeSourceFullPass.Complete);
        _written.Single().RemovePaths.Should().HaveCount(KnowledgeSourceSyncService.SuspectListingFloor - 1);
    }

    [Test]
    public async Task TheFullPass_ImportsTheListedReadablePagesWithoutADocument()
    {
        Stored.LastFullPassTime = Now.AddDays(-2);
        _documents.Add(Document("101"));
        _client.Changed = new ConfluencePageListing([Page("102", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        _client.PageIds = new ConfluencePageIdListing(
            [
                new ConfluencePageRef("101", ConfluencePageAccess.Readable),
                new ConfluencePageRef("102", ConfluencePageAccess.Readable),
                new ConfluencePageRef("201", ConfluencePageAccess.Readable),
                new ConfluencePageRef("202", ConfluencePageAccess.Readable),
                new ConfluencePageRef("203", ConfluencePageAccess.Unverified),
                new ConfluencePageRef("204", ConfluencePageAccess.Restricted)
            ],
            ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        _client.ByIdRequests.Should().ContainSingle().Which.Should().Equal("201", "202");
        var set = _written.Single();
        set.Documents.Select(x => x.Path).Should().Equal("102", "201", "202");
        set.RemovePaths.Should().BeEmpty();
        result.ReimportedPages.Should().Be(2);
        result.UnverifiedPages.Should().Be(1);
        result.RestrictedPages.Should().Be(0, "a restricted page with no document and not in the changed listing is not counted");
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Complete);
        Stored.LastFullPassTime.Should().Be(Now);
    }

    [Test]
    public async Task PagesLeftToImport_PastThePageBudget_LeaveTheFullPassIncomplete_ButItStillArchives()
    {
        _options.MaxPagesPerSync = 3;
        Stored.LastFullPassTime = Now.AddDays(-2);
        _documents.AddRange([Document("101"), Document("500")]);
        _client.Changed = new ConfluencePageListing([Page("102", LastSync.AddHours(1))], ConfluenceListingStop.Complete) { OversizedPages = 1 };
        _client.PageIds = new ConfluencePageIdListing(
            [
                new ConfluencePageRef("101", ConfluencePageAccess.Readable),
                new ConfluencePageRef("102", ConfluencePageAccess.Readable),
                new ConfluencePageRef("201", ConfluencePageAccess.Readable),
                new ConfluencePageRef("202", ConfluencePageAccess.Readable),
                new ConfluencePageRef("203", ConfluencePageAccess.Readable)
            ],
            ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        _client.ByIdRequests.Should().ContainSingle().Which.Should().Equal(["201"], "the changed and oversized pages spent the rest of the budget");
        var set = _written.Single();
        set.Documents.Select(x => x.Path).Should().Equal("102", "201");
        set.RemovePaths.Should().BeEquivalentTo(["500"]);
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Incomplete);
        result.FullPassReason.Should().Be(KnowledgeSourceSyncCodes.ReimportBudgetReached);
        result.OversizedPages.Should().Be(1);
        result.ResultCode.Should().Be(KnowledgeSourceSyncCodes.SyncedPartial);
        Stored.LastFullPassTime.Should().Be(Now.AddDays(-2));
        Stored.LastSyncedTime.Should().Be(Now);
    }

    [Test]
    public async Task AReadOfThePagesToImportThatStopsEarly_LeavesTheFullPassIncomplete()
    {
        Stored.LastFullPassTime = Now.AddDays(-2);
        _client.PageIds = new ConfluencePageIdListing(
            [new ConfluencePageRef("201", ConfluencePageAccess.Readable), new ConfluencePageRef("202", ConfluencePageAccess.Readable)],
            ConfluenceListingStop.Complete);
        _client.ById = _ => new ConfluencePageListing([Page("201", LastSync)], ConfluenceListingStop.NextLinkRefused);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        _written.Single().Documents.Select(x => x.Path).Should().Equal("201");
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Incomplete);
        result.FullPassReason.Should().Be(KnowledgeSourceSyncCodes.ReimportStopped);
        result.ReimportStop.Should().Be(ConfluenceListingStop.NextLinkRefused);
        Stored.LastFullPassTime.Should().Be(Now.AddDays(-2));
        _logs.Entries.Should().Contain(x => x.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && x.FullText.Contains(ConfluenceListingStops.NextLinkRefused, StringComparison.Ordinal));
    }

    [Test]
    public async Task UnverifiedPages_AreNotImported_AndTheirDocumentsAreKept()
    {
        Stored.LastFullPassTime = Now.AddDays(-2);
        _documents.AddRange([Document("101"), Document("102")]);
        _client.Changed = new ConfluencePageListing(
            [Page("101", LastSync.AddHours(1), access: ConfluencePageAccess.Unverified), Page("102", LastSync.AddHours(2))],
            ConfluenceListingStop.Complete);
        _client.PageIds = new ConfluencePageIdListing(
            [new ConfluencePageRef("101", ConfluencePageAccess.Unverified), new ConfluencePageRef("102", ConfluencePageAccess.Readable)],
            ConfluenceListingStop.Complete);

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        var set = _written.Single();
        set.Documents.Select(x => x.Path).Should().Equal("102");
        set.RemovePaths.Should().BeEmpty();
        result.UnverifiedPages.Should().Be(1);
        result.RestrictedPages.Should().Be(0);
        result.ResultCode.Should().Be(KnowledgeSourceSyncCodes.SyncedPartial);
        result.WarningCount.Should().Be(1);
        _client.Calls.Should().NotContain("by_id", "an unverified page is not imported, not even by the full pass");
    }

    [TestCase("disabled")]
    [TestCase("site")]
    [TestCase("spaces")]
    [TestCase("labels")]
    [TestCase("root")]
    public async Task ACursorForASourceDisabledOrRescopedMeanwhile_IsNotWritten(string change)
    {
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        _client.OnChanged = () =>
        {
            switch (change)
            {
                case "disabled":
                    Stored.DisabledTime = Now;
                    break;
                case "site":
                    Stored.BaseUrl = "https://other.atlassian.net";
                    break;
                case "spaces":
                    Stored.SpaceKeys = "ENG";
                    break;
                case "labels":
                    Stored.LabelFilter = null;
                    break;
                case "root":
                    Stored.RootPageId = "77";
                    break;
            }
        };

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.Code.Should().Be(KnowledgeSourceSyncCodes.Synced);
        result.CursorMoved.Should().BeFalse();
        result.CursorCode.Should().Be(KnowledgeSourceSyncCodes.CursorConflict);
        Stored.LastSyncedTime.Should().Be(LastSync);
    }

    [TestCase(false, "disabled_time IS NULL", "base_url = @", "space_keys = @", "label_filter = @", "root_page_id IS NULL", "archived_time IS NULL")]
    [TestCase(true, "[DisabledTime] IS NULL", "[BaseUrl] = @", "[SpaceKeys] = @", "[LabelFilter] = @", "[RootPageId] IS NULL", "[ArchivedTime] IS NULL")]
    public async Task SaveCursor_IsConditionalOnTheLiveEnabledSource_ItsSiteAndScope_AndItsCursors_Translates(
        bool sqlServer, string enabled, string site, string spaces, string labels, string root, string live)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture())
            .ThenRow(SourceId, ProjectId, SiteUrl, "ENG,OPS", "loans", DBNull.Value, Encrypted, LastSync, RecentFullPass, DBNull.Value, DBNull.Value)
            .ThenRowsAffected(1);
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);

        var result = await Service(capture.Factory()).SyncAsync(SourceId, CancellationToken.None);

        result.CursorMoved.Should().BeTrue();
        capture.Commands.Should().HaveCount(2);
        capture.Commands[1].Should().StartWith("UPDATE")
            .And.Contain(enabled)
            .And.Contain(site)
            .And.Contain(spaces)
            .And.Contain(labels)
            .And.Contain(root)
            .And.Contain(live);
        capture.CommandParameters[1].Values.Should().Contain(SiteUrl).And.Contain("ENG,OPS").And.Contain("loans");
    }

    [TestCase("lock_off", KnowledgeSourceSyncCodes.FeatureOff)]
    [TestCase("missing", KnowledgeSourceSyncCodes.NotFound)]
    [TestCase("archived", KnowledgeSourceSyncCodes.Archived)]
    [TestCase("disabled", KnowledgeSourceSyncCodes.Disabled)]
    public async Task NothingReachesTheSite_WhileTheLockIsOff_OrTheSourceIsMissingArchivedOrDisabled(string state, string code)
    {
        switch (state)
        {
            case "lock_off":
                _options.Enabled = false;
                break;
            case "missing":
                _sources.Clear();
                break;
            case "archived":
                Stored.ArchivedTime = Now.AddDays(-1);
                break;
            case "disabled":
                Stored.DisabledTime = Now.AddDays(-1);
                break;
        }

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.Code.Should().Be(code);
        _client.Calls.Should().BeEmpty();
        _encryption.Verify(x => x.Decrypt(It.IsAny<string>()), Times.Never);
        _writer.Verify(x => x.WriteAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<ImportedDocumentSet>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestCase("undecryptable")]
    [TestCase("not_json")]
    [TestCase("no_token")]
    public async Task UnreadableCredentials_AnswerWithoutReachingTheSite(string stored)
    {
        switch (stored)
        {
            case "undecryptable":
                _encryption.Setup(x => x.Decrypt(Encrypted)).Throws(new CryptographicException("bad key"));
                break;
            case "not_json":
                _encryption.Setup(x => x.Decrypt(Encrypted)).Returns(ApiToken);
                break;
            case "no_token":
                _encryption.Setup(x => x.Decrypt(Encrypted)).Returns($$"""{"email":"{{Email}}"}""");
                break;
        }

        var result = await Service().SyncAsync(SourceId, CancellationToken.None);

        result.Code.Should().Be(KnowledgeSourceSyncCodes.CredentialsUnreadable);
        _client.Calls.Should().BeEmpty();
        _logs.Entries.Should().ContainSingle(x => x.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
        _logs.Entries.Should().NotContain(x => x.FullText.Contains(ApiToken, StringComparison.Ordinal) || x.FullText.Contains(Email, StringComparison.Ordinal));
    }

    [Test]
    public async Task TheLog_CarriesIdsAndCounts_NeverATitleUrlLabelOrCredential()
    {
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1), labels: ["secret-label"])], ConfluenceListingStop.Complete);

        await Service().SyncAsync(SourceId, CancellationToken.None);

        _logs.Entries.Should().NotBeEmpty();
        _logs.Entries.Should().NotContain(x =>
            x.FullText.Contains("Page 101", StringComparison.Ordinal)
            || x.FullText.Contains(SiteUrl, StringComparison.Ordinal)
            || x.FullText.Contains("secret-label", StringComparison.Ordinal)
            || x.FullText.Contains(Email, StringComparison.Ordinal)
            || x.FullText.Contains(ApiToken, StringComparison.Ordinal));
    }

    [Test]
    public void CredentialsJson_RoundTrips_InItsStoredShape()
    {
        var json = KnowledgeSourceCredentialsJson.Write(new ConfluenceCredentials(Email, ApiToken));

        json.Should().Be($$"""{"email":"{{Email}}","apiToken":"{{ApiToken}}"}""");
        KnowledgeSourceCredentialsJson.Read(json).Should().Be(new ConfluenceCredentials(Email, ApiToken));
    }

    [Test]
    public async Task Task_ARequesterWhoMayCurateAndHoldsDataSourceAdmin_RunsTheSync()
    {
        _client.Changed = new ConfluencePageListing(
            [Page("101", LastSync.AddHours(1)), Page("102", LastSync.AddHours(2), access: ConfluencePageAccess.Restricted)],
            ConfluenceListingStop.Complete);

        var outcome = await ExecuteAsync(Request("ext-curator"));

        outcome.SkippedCode.Should().BeNull();
        outcome.WarningCount.Should().Be(1);
        _client.Calls.Should().Equal("changed");
        _heartbeat.Verify(x => x.BeatAsync(TaskId, It.IsAny<CancellationToken>()), Times.Once);

        var synced = _world.Audit.Single(Email, ApiToken, SiteUrl, "Page 101", "Engineering wiki", "loans");
        synced.Action.Should().Be(SecurityAuditActions.KnowledgeSourceSynced);
        synced.Outcome.Should().Be(SecurityAuditOutcomes.Success);
        synced.ResourceType.Should().Be(SecurityAuditResources.KnowledgeSource);
        synced.ResourceId.Should().Be(SourceId.ToString(CultureInfo.InvariantCulture));
        synced.ProjectId.Should().Be(ProjectId);
        synced.DetailsJson.Should()
            .Contain($"\"taskId\":{TaskId}")
            .And.Contain("\"result\":\"synced\"")
            .And.Contain("\"added\":1")
            .And.Contain("\"skippedRestricted\":1");
    }

    [Test]
    public async Task Task_ASyncThatFails_IsOnRecordWithTheFailureCode_AndFailsTheTask()
    {
        _client.ChangedFailure = new HttpRequestException("site down at https://acme.atlassian.net");

        var execute = () => ExecuteAsync(Request("ext-curator"));

        await execute.Should().ThrowAsync<HttpRequestException>();
        var failed = _world.Audit.Single(SiteUrl, "acme.atlassian.net", Email, ApiToken);
        failed.Action.Should().Be(SecurityAuditActions.KnowledgeSourceSynced);
        failed.Outcome.Should().Be(SecurityAuditOutcomes.Failure);
        failed.DetailsJson.Should().Contain("\"result\":\"failed\"").And.Contain("\"added\":null");
    }

    [Test]
    public void Task_ASkippedTask_IsOnRecordWithTheReasonsCodeOnly()
    {
        var skipped = Executor(null!, null!).SkippedEvent(new BackgroundTaskContext(TaskId, SourceId, 3), BackgroundTaskFailureCodes.Forbidden);

        skipped.Should().NotBeNull();
        skipped!.Action.Should().Be(SecurityAuditActions.KnowledgeSourceSyncSkipped);
        skipped.Outcome.Should().Be(SecurityAuditOutcomes.Refused);
        skipped.ResourceType.Should().Be(SecurityAuditResources.KnowledgeSource);
        skipped.ResourceId.Should().Be(SourceId.ToString(CultureInfo.InvariantCulture));
        skipped.Details!.ToJson().Should().Be($"{{\"taskId\":{TaskId},\"reason\":\"forbidden\"}}");
    }

    [Test]
    public async Task Task_ALiveAdmin_RunsTheSyncInTheJobScope()
    {
        var outcome = await ExecuteInJobAsync("ext-root");

        outcome.SkippedCode.Should().BeNull();
        _client.Calls.Should().Equal("changed");
    }

    [Test]
    public async Task Task_AProjectAdminWhoHoldsDataSourceAdmin_RunsTheSyncInTheJobScope()
    {
        var outcome = await ExecuteInJobAsync("ext-curator");

        outcome.SkippedCode.Should().BeNull("a job's run-as scope carries Manage, never Curate");
        _client.Calls.Should().Equal("changed");
    }

    [TestCase("ext-member", Description = "a ProjectAdmin without DataSourceAdmin")]
    [TestCase("ext-editor", Description = "a DataSourceAdmin who may not curate the project")]
    public async Task Task_ARequesterWhoLostCurateOrDataSourceAdmin_IsSkipped_WithoutReachingTheSite(string externalId)
    {
        var outcome = await ExecuteAsync(Request(externalId));

        outcome.SkippedCode.Should().Be(BackgroundTaskFailureCodes.Forbidden);
        _client.Calls.Should().BeEmpty();
        _encryption.Verify(x => x.Decrypt(It.IsAny<string>()), Times.Never);
        _heartbeat.Verify(x => x.BeatAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task Task_AnAbandonedTask_IsSkipped_WithoutReachingTheSite()
    {
        _heartbeat.Setup(x => x.BeatAsync(TaskId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var outcome = await ExecuteAsync(Request("ext-curator"));

        outcome.SkippedCode.Should().Be(BackgroundTaskFailureCodes.Abandoned);
        _client.Calls.Should().BeEmpty();
    }

    [TestCase("missing", BackgroundTaskFailureCodes.NotFound)]
    [TestCase("archived", BackgroundTaskFailureCodes.NotFound)]
    [TestCase("disabled", KnowledgeSourceSyncCodes.Disabled)]
    [TestCase("lock_off", KnowledgeSourceSyncCodes.FeatureOff)]
    public async Task Task_ASourceThatCannotSync_IsSkipped_WithoutReachingTheSite(string state, string code)
    {
        switch (state)
        {
            case "missing":
                _sources.Clear();
                break;
            case "archived":
                Stored.ArchivedTime = Now.AddDays(-1);
                break;
            case "disabled":
                Stored.DisabledTime = Now.AddDays(-1);
                break;
            case "lock_off":
                _options.Enabled = false;
                break;
        }

        var outcome = await ExecuteAsync(Request("ext-curator"));

        outcome.SkippedCode.Should().Be(code);
        _client.Calls.Should().BeEmpty();
    }

    [Test]
    public async Task Task_UnreadableCredentials_FailTheTask()
    {
        _encryption.Setup(x => x.Decrypt(Encrypted)).Throws(new CryptographicException("bad key"));

        var execute = () => ExecuteAsync(Request("ext-curator"));

        (await execute.Should().ThrowAsync<BackgroundTaskFailedException>())
            .Which.FailureCode.Should().Be(KnowledgeSourceSyncCodes.CredentialsUnreadable);
        _client.Calls.Should().BeEmpty();
        var failed = _world.Audit.Single(Email, ApiToken);
        failed.Action.Should().Be(SecurityAuditActions.KnowledgeSourceSynced);
        failed.Outcome.Should().Be(SecurityAuditOutcomes.Failure);
        failed.DetailsJson.Should().Contain("\"result\":\"credentials_unreadable\"");
    }

    // A website source goes to its own sync, after the same checks, and its event carries what robots.txt kept out.
    [TestCase("ext-curator", 1)]
    [TestCase("ext-editor", 0)]
    public async Task Task_AWebsiteSource_IsSyncedAsOne_AfterTheSameChecks(string externalId, int synced)
    {
        Stored.Type = KnowledgeSourceType.Website;
        var outcome = await ExecuteInJobAsync(externalId);

        _websites.Synced.Should().Equal(Enumerable.Repeat(SourceId, synced));
        _client.Calls.Should().BeEmpty();
        outcome.SkippedCode.Should().Be(synced == 1 ? null : BackgroundTaskFailureCodes.Forbidden);
        if (synced == 1)
        {
            _world.Audit.Single().DetailsJson.Should().Contain("\"added\":3").And.Contain("\"excludedByRobots\":2");
        }
    }

    [Test]
    public void Task_IsTheKnowledgeSourceSyncKind_GivenUpOnlyAfterItsTimeout()
    {
        var executor = Executor(null!, null!);

        executor.Kind.Should().Be(BackgroundTaskKind.KnowledgeSourceSync);
        executor.AbandonAfter.Should().BeGreaterThan(KnowledgeSourceSyncTaskExecutor.SyncTimeout);
    }

    [Test]
    public async Task Task_APartialSync_SucceedsWithWarnings_AndIsOnRecordAsSyncedPartial()
    {
        _client.Changed = new ConfluencePageListing(
            [Page("101", LastSync.AddHours(1)), Page("102", LastSync.AddHours(2), access: ConfluencePageAccess.Unverified)],
            ConfluenceListingStop.BudgetReached);

        var outcome = await ExecuteAsync(Request("ext-curator"));

        outcome.SkippedCode.Should().BeNull();
        outcome.WarningCount.Should().Be(2, "one unverified page, and the listing stopped at the budget");
        var synced = _world.Audit.Single(Email, ApiToken, SiteUrl, "Page 101", "Engineering wiki", "loans");
        synced.Outcome.Should().Be(SecurityAuditOutcomes.Success);
        synced.DetailsJson.Should()
            .Contain("\"result\":\"synced_partial\"")
            .And.Contain("\"added\":1")
            .And.Contain("\"skippedRestricted\":0")
            .And.Contain("\"unverified\":1")
            .And.Contain("\"oversized\":0")
            .And.Contain("\"overChunkLimit\":0")
            .And.Contain("\"plainFallback\":0")
            .And.Contain("\"reimported\":0")
            .And.Contain("\"listingComplete\":false")
            .And.Contain("\"listingStop\":\"budget_reached\"")
            .And.Contain("\"fullPass\":\"not_due\"")
            .And.Contain("\"cursorMoved\":true")
            .And.Contain("\"reindexFailed\":false")
            .And.NotContain(SecurityAuditDetails.WithheldValue);
    }

    [Test]
    public async Task Task_ASyncWhoseReindexDidNotComplete_IsOnRecordWithIt()
    {
        _client.Changed = new ConfluencePageListing([Page("101", LastSync.AddHours(1))], ConfluenceListingStop.Complete);
        _writer
            .Setup(x => x.WriteAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<ImportedDocumentSet>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImportedDocumentWriteResult(1, 0, 0, 0, 1) { ReindexFailed = true });

        var outcome = await ExecuteAsync(Request("ext-curator"));

        outcome.SkippedCode.Should().BeNull();
        var synced = _world.Audit.Single(Email, ApiToken, SiteUrl, "Page 101", "Engineering wiki", "loans");
        synced.Outcome.Should().Be(SecurityAuditOutcomes.Success);
        synced.DetailsJson.Should()
            .Contain("\"result\":\"synced\"")
            .And.Contain("\"reindexFailed\":true");
    }

    [Test]
    public async Task Task_AStalledListing_FailsTheTaskWithItsCode_AndIsOnRecord()
    {
        _client.Changed = new ConfluencePageListing([], ConfluenceListingStop.BudgetReached);

        var execute = () => ExecuteAsync(Request("ext-curator"));

        (await execute.Should().ThrowAsync<BackgroundTaskFailedException>())
            .Which.FailureCode.Should().Be(KnowledgeSourceSyncCodes.ListingStalled);
        var failed = _world.Audit.Single(Email, ApiToken);
        failed.Outcome.Should().Be(SecurityAuditOutcomes.Failure);
        failed.DetailsJson.Should()
            .Contain("\"result\":\"listing_stalled\"")
            .And.Contain("\"listingComplete\":false")
            .And.Contain("\"cursorMoved\":false");
    }

    [Test]
    public async Task Task_ASyncPastItsTimeLimit_FailsWithSyncTimeout()
    {
        _client.OnChanged = () => _time.Advance(KnowledgeSourceSyncTaskExecutor.SyncTimeout);

        var execute = () => ExecuteAsync(Request("ext-curator"));

        (await execute.Should().ThrowAsync<BackgroundTaskFailedException>())
            .Which.FailureCode.Should().Be(KnowledgeSourceSyncCodes.SyncTimeout);
        _writer.Verify(x => x.WriteAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<ImportedDocumentSet>>(), It.IsAny<CancellationToken>()), Times.Never);
        _world.Audit.Single(Email, ApiToken).DetailsJson.Should().Contain("\"result\":\"sync_timeout\"");
    }

    [Test]
    public async Task Task_TheCallersCancellation_IsCancelled_NotATimeout()
    {
        using var cancellation = new CancellationTokenSource();
        _client.OnChanged = cancellation.Cancel;

        var execute = () => ExecuteAsync(Request("ext-curator"), cancellation.Token);

        await execute.Should().ThrowAsync<OperationCanceledException>();
        _world.Audit.Single(Email, ApiToken).DetailsJson.Should().Contain("\"result\":\"cancelled\"");
    }

    [Test]
    public async Task Task_ASiteThatRefusesTheCredentials_FailsWithSiteUnauthorized()
    {
        _client.ChangedFailure = ConfluenceRequestException.ForStatus(HttpStatusCode.Unauthorized);

        var execute = () => ExecuteAsync(Request("ext-curator"));

        var thrown = await execute.Should().ThrowAsync<ConfluenceRequestException>();
        BackgroundTaskFailureCodes.Of(thrown.Which).Should().Be(BackgroundTaskFailureCodes.SiteUnauthorized);
        _world.Audit.Single(Email, ApiToken, SiteUrl).DetailsJson.Should().Contain("\"result\":\"site_unauthorized\"");
    }

    [TestCase(HttpStatusCode.Unauthorized, BackgroundTaskFailureCodes.SiteUnauthorized)]
    [TestCase(HttpStatusCode.Forbidden, BackgroundTaskFailureCodes.SiteForbidden)]
    [TestCase(HttpStatusCode.TooManyRequests, BackgroundTaskFailureCodes.SiteRateLimited)]
    [TestCase(HttpStatusCode.ServiceUnavailable, BackgroundTaskFailureCodes.SiteRateLimited)]
    [TestCase(HttpStatusCode.NotFound, BackgroundTaskFailureCodes.SiteError)]
    [TestCase(HttpStatusCode.InternalServerError, BackgroundTaskFailureCodes.SiteError)]
    public void ASiteStatusFailure_HasItsFailureCode(HttpStatusCode status, string code)
    {
        BackgroundTaskFailureCodes.Of(ConfluenceRequestException.ForStatus(status)).Should().Be(code);
    }

    [Test]
    public void OtherSiteFailures_HaveTheirFailureCodes()
    {
        BackgroundTaskFailureCodes.Of(ConfluenceRequestException.Unreachable()).Should().Be(BackgroundTaskFailureCodes.SiteUnreachable);
        BackgroundTaskFailureCodes.Of(ConfluenceRequestException.TimedOut()).Should().Be(BackgroundTaskFailureCodes.SiteUnreachable);
        BackgroundTaskFailureCodes.Of(ConfluenceRequestException.Unreadable()).Should().Be(BackgroundTaskFailureCodes.SiteMalformed);
        BackgroundTaskFailureCodes.Of(ConfluenceRequestException.Malformed()).Should().Be(BackgroundTaskFailureCodes.SiteMalformed);
        BackgroundTaskFailureCodes.Of(new KnowledgeSourceRefusedException("refused")).Should().Be(BackgroundTaskFailureCodes.HostNotAllowed);
        BackgroundTaskFailureCodes.Of(new OperationCanceledException()).Should().Be(BackgroundTaskFailureCodes.Cancelled);
        BackgroundTaskFailureCodes.Of(new BackgroundTaskFailedException(KnowledgeSourceSyncCodes.SyncTimeout)).Should().Be(KnowledgeSourceSyncCodes.SyncTimeout);
    }

    [TestCase("ext-gone", Description = "no such user")]
    [TestCase("ext-disabled", Description = "a disabled user")]
    [TestCase(null, Description = "no run-as: an unmarked job scope")]
    public async Task Task_ARequesterWhoIsGoneDisabledOrNotSet_IsSkippedInTheJobScope_WithoutReachingTheSite(string? externalId)
    {
        _world.FunctionalUser(7, "ext-disabled", RoleService.RoleLevels.Editor, BeaconPermissions.DataSourceAdmin).IsEnabled = false;
        _world.Member(ProjectId, 7, ProjectRole.ProjectAdmin);

        var outcome = await ExecuteInJobAsync(externalId);

        outcome.SkippedCode.Should().Be(BackgroundTaskFailureCodes.Forbidden);
        _client.Calls.Should().BeEmpty();
        _encryption.Verify(x => x.Decrypt(It.IsAny<string>()), Times.Never);
        _heartbeat.Verify(x => x.BeatAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static TestRequestPrincipal Request(string externalId)
        => TestRequestPrincipal.For(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, externalId)], "Cookies")));

    private static ConfluencePage Page(
        string id,
        DateTime modified,
        int version = 1,
        ConfluencePageAccess access = ConfluencePageAccess.Readable,
        string body = "<p>Loans are paid monthly.</p>",
        string[]? labels = null,
        string[]? ancestors = null)
        => new(
            id,
            $"Page {id}",
            "ENG",
            version,
            modified,
            body,
            ancestors ?? [],
            labels ?? [],
            $"{SiteUrl}/wiki/spaces/ENG/pages/{id}/Page+{id}",
            access);

    private static ProjectKnowledgeSource Source()
        => new()
        {
            Id = SourceId,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Confluence,
            Name = "Engineering wiki",
            BaseUrl = SiteUrl,
            SpaceKeys = "ENG,OPS",
            LabelFilter = "loans",
            EncryptedCredentials = Encrypted,
            LastSyncedTime = LastSync,
            LastFullPassTime = RecentFullPass,
            CreatedByUserId = "ext-curator"
        };

    private static ProjectImportedDocument Document(string path, string sourceKey = SourceKey, int projectId = ProjectId)
        => new()
        {
            ProjectId = projectId,
            SourceKey = sourceKey,
            Path = path,
            Title = $"Page {path}",
            ContentHash = "hash",
            Content = "content"
        };

    private KnowledgeSourceSyncService Service(IDbContextFactory<BeaconContext>? factory = null)
        => new(
            factory ?? _world.Factory(),
            _client,
            _writer.Object,
            _encryption.Object,
            Options.Create(_options),
            _time,
            _logs.For<KnowledgeSourceSyncService>());

    private async Task<BackgroundTaskOutcome> ExecuteAsync(TestRequestPrincipal principal, CancellationToken cancellationToken = default)
    {
        await using var provider = Services(principal);
        await using var scope = provider.CreateAsyncScope();

        return await Executor(scope.ServiceProvider).ExecuteAsync(new BackgroundTaskContext(TaskId, SourceId, 3), cancellationToken);
    }

    // The job's scope: no request, run as the user who started the task (none: an unmarked scope), as the background task
    // service sets it.
    private async Task<BackgroundTaskOutcome> ExecuteInJobAsync(string? externalId)
    {
        await using var provider = Services(TestRequestPrincipal.OffRequest());
        await using var scope = provider.CreateAsyncScope();
        if (externalId != null)
        {
            scope.ServiceProvider.GetRequiredService<IRunAsScope>().RunAs(externalId);
        }

        return await Executor(scope.ServiceProvider).ExecuteAsync(new BackgroundTaskContext(TaskId, SourceId, 1), CancellationToken.None);
    }

    private KnowledgeSourceSyncTaskExecutor Executor(IServiceProvider services)
        => Executor(services.GetRequiredService<IProjectAccessEvaluator>(), services.GetRequiredService<BackgroundTaskRequesterPermissions>());

    private KnowledgeSourceSyncTaskExecutor Executor(IProjectAccessEvaluator projectAccess, BackgroundTaskRequesterPermissions permissions)
        => new(Service(), _websites, projectAccess, permissions, _heartbeat.Object, _world.Factory(), _world.Audit, _time);

    private ServiceProvider Services(TestRequestPrincipal principal)
    {
        var services = new ServiceCollection();
        _world.Register(services);
        services.AddSingleton<IBeaconRequestPrincipal>(principal);
        services.AddScoped<BackgroundTaskRequesterPermissions>();

        return services.BuildServiceProvider();
    }

    private sealed class FakeWebsiteSync : IWebsiteSyncService
    {
        public List<int> Synced { get; } = [];

        public Task<KnowledgeSourceSyncResult> SyncAsync(int knowledgeSourceId, CancellationToken cancellationToken)
        {
            Synced.Add(knowledgeSourceId);

            return Task.FromResult(new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.Synced)
            {
                Added = 3,
                ExcludedByRobotsPages = 2,
                ListingComplete = true,
                WebsiteStop = WebsiteListingStop.Complete,
                FullPass = KnowledgeSourceFullPass.Complete,
                CursorMoved = true
            });
        }
    }

    /// <summary>The site, as the sync reads it: the listings a test sets, the calls made in order, and what they carried.</summary>
    private sealed class FakeConfluenceClient : IConfluenceClient
    {
        public ConfluencePageListing Changed { get; set; } = new([], ConfluenceListingStop.Complete);

        public ConfluencePageIdListing PageIds { get; set; } = new([], ConfluenceListingStop.Complete);

        public Exception? ChangedFailure { get; set; }

        public Exception? PageIdsFailure { get; set; }

        /// <summary>
        /// The answer to a by-id read of the pages the full pass imports, from the ids asked for; by default each id as a
        /// readable page, the read complete.
        /// </summary>
        public Func<IReadOnlyList<string>, ConfluencePageListing> ById { get; set; } = ids =>
            new ConfluencePageListing(
                ids
                    .Select(x => Page(x, LastSync.AddHours(-48)))
                    .ToList(),
                ConfluenceListingStop.Complete);

        /// <summary>Runs while the changed pages are read: for a test that changes the stored source meanwhile.</summary>
        public Action? OnChanged { get; set; }

        public List<string> Calls { get; } = [];

        /// <summary>The ids each by-id read asked for.</summary>
        public List<IReadOnlyList<string>> ByIdRequests { get; } = [];

        /// <summary>The restriction cache each listing was given, in call order.</summary>
        public List<ConfluenceRestrictionCache> Caches { get; } = [];

        public string? SiteUrl { get; private set; }

        public ConfluenceCredentials? Credentials { get; private set; }

        public ConfluenceScope? Scope { get; private set; }

        public DateTime? ModifiedSince { get; private set; }

        public Task<ConfluencePageListing> GetChangedPagesAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            ConfluenceScope scope,
            DateTime? modifiedSinceUtc,
            ConfluenceRestrictionCache restrictions,
            CancellationToken cancellationToken)
        {
            Calls.Add("changed");
            Caches.Add(restrictions);
            SiteUrl = siteUrl;
            Credentials = credentials;
            Scope = scope;
            ModifiedSince = modifiedSinceUtc;
            OnChanged?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();

            return ChangedFailure == null ? Task.FromResult(Changed) : Task.FromException<ConfluencePageListing>(ChangedFailure);
        }

        public Task<ConfluencePageIdListing> GetPageIdsAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            ConfluenceScope scope,
            ConfluenceRestrictionCache restrictions,
            CancellationToken cancellationToken)
        {
            Calls.Add("page_ids");
            Caches.Add(restrictions);

            return PageIdsFailure == null ? Task.FromResult(PageIds) : Task.FromException<ConfluencePageIdListing>(PageIdsFailure);
        }

        public Task<ConfluencePageListing> GetPagesByIdAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            ConfluenceScope scope,
            IReadOnlyList<string> pageIds,
            ConfluenceRestrictionCache restrictions,
            CancellationToken cancellationToken)
        {
            Calls.Add("by_id");
            Caches.Add(restrictions);
            ByIdRequests.Add(pageIds.ToList());

            return Task.FromResult(ById(pageIds));
        }

        public Task<ConfluenceConnectionTestResult> TestConnectionAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            IReadOnlyList<string> spaceKeys,
            CancellationToken cancellationToken)
        {
            Calls.Add("test");

            return Task.FromResult(new ConfluenceConnectionTestResult(ConfluenceConnectionStatus.Ok, null));
        }
    }
}
