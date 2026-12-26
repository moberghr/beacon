using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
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

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// One knowledge source's syncs through the REAL <see cref="ImportedDocumentWriter"/> over list-backed async doubles (no
/// database, §4.7): the documents, their chunks and vectors, and the source's cursors end as the pages say. A page added,
/// updated, unchanged and gone from the site ends as an added, rewritten, untouched and archived document; an archived
/// document drops its chunks and vectors; a restricted page is never kept; the cursor moves after the write.
/// </summary>
[TestFixture]
public class KnowledgeSourceSyncWithWriterTests
{
    private const int ProjectId = 4;
    private const int SourceId = 12;
    private const string SourceKey = "confluence:12";
    private const string SiteUrl = "https://acme.atlassian.net";

    private static readonly DateTime Start = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private DocsStore _store = null!;
    private OnePageClient _client = null!;
    private FakeTimeProvider _time = null!;
    private Mock<IDocChunkIndexingService> _indexer = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new DocsStore();
        _store.ListFor<ProjectKnowledgeSource>().Add(new ProjectKnowledgeSource
        {
            Id = SourceId,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Confluence,
            Name = "Wiki",
            BaseUrl = SiteUrl,
            SpaceKeys = "ENG",
            EncryptedCredentials = "cipher"
        });
        _client = new OnePageClient();
        _time = new FakeTimeProvider(new DateTimeOffset(Start));
        _indexer = new Mock<IDocChunkIndexingService>();
    }

    [Test]
    public async Task AFirstSync_AddsEveryListedPage_WithItsSourceColumnsAndChunks_AndMovesTheCursors()
    {
        _client.Changed = [Page("101", "Loans are paid monthly.", 3), Page("102", "Claims live elsewhere.", 1)];
        _client.Listed = ["101", "102"];

        var result = await SyncAsync();

        result.Code.Should().Be(KnowledgeSourceSyncCodes.Synced);
        result.Added.Should().Be(2);
        var loans = _store.Documents.Single(x => x.Path == "101");
        loans.SourceKey.Should().Be(SourceKey);
        loans.ProjectId.Should().Be(ProjectId);
        loans.KnowledgeSourceId.Should().Be(SourceId);
        loans.SourceUrl.Should().Be($"{SiteUrl}/wiki/spaces/ENG/pages/101/Page+101");
        loans.SourceVersion.Should().Be("3");
        loans.Content.Should().Contain("Loans are paid monthly.");
        loans.ArchivedTime.Should().BeNull();
        _store.Chunks.Should().Contain(x => x.ImportedDocumentId == loans.Id && x.ProjectId == ProjectId);
        var source = _store.ListFor<ProjectKnowledgeSource>().Single();
        source.LastSyncedTime.Should().NotBeNull("the cursor moves once the documents are written");
        source.LastFullPassTime.Should().Be(Start, "a complete first listing is a complete full pass");
    }

    [Test]
    public async Task ALaterFullPass_AddsUpdatesLeavesAndArchives_AsThePagesSay_AndDropsTheArchivedOnesChunksAndVectors()
    {
        _client.Changed = [Page("101", "Loans are paid monthly.", 1), Page("102", "Claims live elsewhere.", 1), Page("103", "Merchants get paid up front.", 1)];
        _client.Listed = ["101", "102", "103"];
        await SyncAsync();
        var gone = _store.Documents.Single(x => x.Path == "102");
        var goneChunkIds = _store.Chunks.Where(x => x.ImportedDocumentId == gone.Id).Select(x => x.Id).ToList();
        goneChunkIds.Should().NotBeEmpty();
        foreach (var chunkId in goneChunkIds)
        {
            _store.Embeddings.Add(new McpEmbedding { Id = 9000 + chunkId, ProjectId = ProjectId, OwnerType = McpEmbeddingOwnerType.DocChunk, OwnerId = chunkId, EmbeddingBytes = [], Model = "m" });
        }

        var untouchedBefore = _store.Documents.Single(x => x.Path == "103").ImportedTime;
        _time.Advance(TimeSpan.FromHours(24));
        _client.Changed =
        [
            Page("101", "Loans are paid in two instalments.", 2),
            Page("103", "Merchants get paid up front.", 1),
            Page("104", "Chargebacks take a week.", 1)
        ];
        _client.Listed = ["101", "103", "104"];

        var result = await SyncAsync();

        result.Code.Should().Be(KnowledgeSourceSyncCodes.Synced);
        result.FullPass.Should().Be(KnowledgeSourceFullPass.Complete);
        result.Added.Should().Be(1, "104 is new");
        result.Updated.Should().Be(1, "101 changed its text and version");
        result.Unchanged.Should().Be(1, "103 came back as it was");
        result.Removed.Should().Be(1, "102 is gone from the site");
        _store.Documents.Single(x => x.Path == "101").Content.Should().Contain("two instalments");
        _store.Documents.Single(x => x.Path == "101").SourceVersion.Should().Be("2");
        _store.Documents.Single(x => x.Path == "103").ImportedTime.Should().Be(untouchedBefore, "an unchanged page is not rewritten");
        _store.Documents.Single(x => x.Path == "104").ArchivedTime.Should().BeNull();
        gone.ArchivedTime.Should().NotBeNull("a page the complete listing no longer holds is archived, never deleted");
        _store.Chunks.Should().NotContain(x => x.ImportedDocumentId == gone.Id);
        _store.Embeddings.Should().NotContain(x => goneChunkIds.Contains(x.OwnerId), "the archived document's vectors go with its chunks");
        _store.Documents.Where(x => x.ArchivedTime == null).Select(x => x.Path).Should().BeEquivalentTo("101", "103", "104");
    }

    [Test]
    public async Task APageThatBecameRestricted_IsArchivedAndItsChunksDropped_AndNeverImportedAgain()
    {
        _client.Changed = [Page("101", "Loans are paid monthly.", 1), Page("102", "Salary bands.", 1)];
        _client.Listed = ["101", "102"];
        await SyncAsync();
        var secret = _store.Documents.Single(x => x.Path == "102");
        _time.Advance(TimeSpan.FromHours(1));
        _client.Changed = [Page("102", "Salary bands, now for HR only.", 2, ConfluencePageAccess.Restricted)];
        _client.Listed = [];

        var result = await SyncAsync();

        result.RestrictedPages.Should().Be(1);
        secret.ArchivedTime.Should().NotBeNull();
        secret.Content.Should().NotContain("HR only", "the restricted text was never written");
        _store.Chunks.Should().NotContain(x => x.ImportedDocumentId == secret.Id);
        _store.Documents.Single(x => x.Path == "101").ArchivedTime.Should().BeNull();
    }

    [Test]
    public async Task ASourceRemovedWhileItsSyncReadsTheSite_GetsNothingWritten_AndTheSyncEndsAsArchived()
    {
        _client.Changed = [Page("101", "Loans are paid monthly.", 1)];
        _client.Listed = ["101"];
        var source = _store.ListFor<ProjectKnowledgeSource>().Single();
        _client.OnChangedPages = () => source.ArchivedTime = Start;

        var result = await SyncAsync();

        result.Code.Should().Be(KnowledgeSourceSyncCodes.Archived);
        _store.Documents.Should().BeEmpty("the writer found the source removed and wrote nothing");
        _store.Chunks.Should().BeEmpty();
        _store.SaveCount.Should().Be(0);
        source.LastSyncedTime.Should().BeNull("the cursor stays where the removal left it");
        source.LastFullPassTime.Should().BeNull();
    }

    // One page of very many short sentences passes the chunk limit: it is left out and counted, the other page of the same
    // sync is imported with its chunks, and the sync ends as a partial one rather than failing.
    [Test]
    public async Task APageOverTheChunkLimit_IsLeftOutAndCounted_AndTheOtherPageIsImported()
    {
        var tooMany = string.Join(" ", Enumerable.Repeat("Ab.", 80_005));
        _client.Changed = [Page("101", "Loans are paid monthly.", 3), Page("102", tooMany, 1)];
        _client.Listed = ["101", "102"];

        var result = await SyncAsync();

        result.Code.Should().Be(KnowledgeSourceSyncCodes.Synced);
        result.ResultCode.Should().Be(KnowledgeSourceSyncCodes.SyncedPartial);
        result.Added.Should().Be(1);
        result.OverChunkLimitPages.Should().Be(1);
        result.WarningCount.Should().Be(1);
        var imported = _store.Documents.Single();
        imported.Path.Should().Be("101");
        _store.Chunks.Should().OnlyContain(x => x.ImportedDocumentId == imported.Id);
        _store.ListFor<ProjectKnowledgeSource>().Single().LastSyncedTime.Should().NotBeNull("the cursor moves past a page that was left out");
    }

    private async Task<KnowledgeSourceSyncResult> SyncAsync()
    {
        var factory = _store.Factory().Object;
        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetEffectiveSettingsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpSettingsData { DocChunkWindowSentences = 5, DocChunkOverlapSentences = 1 });
        var writer = new ImportedDocumentWriter(factory, settings.Object, new RecordingSecurityAudit(), NullLogger<ImportedDocumentWriter>.Instance, _indexer.Object);
        var encryption = new Mock<IEncryptionService>();
        encryption.Setup(x => x.Decrypt("cipher")).Returns("""{"email":"ops@acme.test","apiToken":"token-1"}""");

        return await new KnowledgeSourceSyncService(
                factory,
                _client,
                writer,
                encryption.Object,
                Options.Create(new KnowledgeSourceOptions { Enabled = true }),
                _time,
                NullLogger<KnowledgeSourceSyncService>.Instance)
            .SyncAsync(SourceId, CancellationToken.None);
    }

    private static ConfluencePage Page(string id, string text, int version, ConfluencePageAccess access = ConfluencePageAccess.Readable)
        => new(
            id,
            $"Page {id}",
            "ENG",
            version,
            Start.AddMinutes(-5),
            $"<p>{text}</p>",
            [],
            [],
            $"{SiteUrl}/wiki/spaces/ENG/pages/{id}/Page+{id}",
            access);

    // A site that answers the changed pages and the full-pass id listing as the test sets them.
    private sealed class OnePageClient : IConfluenceClient
    {
        public List<ConfluencePage> Changed { get; set; } = [];

        public List<string> Listed { get; set; } = [];

        // Runs while the sync reads the changed pages: something that happens between the sync's read and its write.
        public Action? OnChangedPages { get; set; }

        public Task<ConfluencePageListing> GetChangedPagesAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            ConfluenceScope scope,
            DateTime? modifiedSinceUtc,
            ConfluenceRestrictionCache restrictions,
            CancellationToken cancellationToken)
        {
            OnChangedPages?.Invoke();

            return Task.FromResult(new ConfluencePageListing(Changed.ToList(), ConfluenceListingStop.Complete));
        }

        public Task<ConfluencePageIdListing> GetPageIdsAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            ConfluenceScope scope,
            ConfluenceRestrictionCache restrictions,
            CancellationToken cancellationToken)
            => Task.FromResult(new ConfluencePageIdListing(
                Listed.Select(x => new ConfluencePageRef(x, ConfluencePageAccess.Readable)).ToList(),
                ConfluenceListingStop.Complete));

        public Task<ConfluencePageListing> GetPagesByIdAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            ConfluenceScope scope,
            IReadOnlyList<string> pageIds,
            ConfluenceRestrictionCache restrictions,
            CancellationToken cancellationToken)
            => Task.FromResult(new ConfluencePageListing([], ConfluenceListingStop.Complete));

        public Task<ConfluenceConnectionTestResult> TestConnectionAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            IReadOnlyList<string> spaceKeys,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
