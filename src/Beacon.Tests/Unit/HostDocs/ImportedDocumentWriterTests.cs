using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostData;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.HostDocs;

[TestFixture]
public class ImportedDocumentWriterTests
{
    private const int ProjectId = 7;
    private const int KnowledgeSourceId = 12;
    private const string SourceKey = "confluence:12";
    private const string HostSourceKey = "docs:dir:docs/wiki";
    private const string OwnSourceKey = "acme-help-center";

    private DocsStore _store = null!;
    private Mock<IDocChunkIndexingService> _indexer = null!;
    private RecordingSecurityAudit _audit = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new DocsStore();
        _indexer = new Mock<IDocChunkIndexingService>();
        _audit = new RecordingSecurityAudit();

        // The knowledge source the pages are written for: live, of the project the writes are for.
        _store.ListFor<ProjectKnowledgeSource>().Add(new ProjectKnowledgeSource
        {
            Id = KnowledgeSourceId,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Confluence,
            Name = "Wiki",
            BaseUrl = "https://wiki.example.com/wiki",
            SpaceKeys = "ENG",
            EncryptedCredentials = "cipher"
        });
    }

    [Test]
    public async Task TwoWritesWithTheSameOutcome_GiveEqualResults_WhateverListsTheyHold()
    {
        var first = await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));
        var second = await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));
        var again = await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));

        // Both list the same document and change nothing, each with a list of its own.
        second.DocumentIds.Should().Equal(again.DocumentIds);
        second.DocumentIds.Should().NotBeSameAs(again.DocumentIds);
        second.Equals(again).Should().BeTrue();
        second.GetHashCode().Should().Be(again.GetHashCode());
        (second == again).Should().BeTrue();

        // The public values still decide: the first write added the document, the second left it alone.
        first.Equals(second).Should().BeFalse();
        second.Equals(second with { ReindexFailed = true }).Should().BeFalse();
        second.Equals(second with { KnowledgeSourceGone = true }).Should().BeFalse();
        second.Equals(second with { LeftOutForChunks = 1 }).Should().BeFalse();
        (second with { LeftOutForChunks = 1 }).GetHashCode().Should().Be((again with { LeftOutForChunks = 1 }).GetHashCode());
        second.Equals(second with { DocumentIds = [] }).Should().BeTrue();
    }

    [Test]
    public async Task AWriteForARemovedKnowledgeSource_WritesNothing_AndSaysTheSourceIsGone()
    {
        Seed(ProjectId, SourceKey, "100", KnowledgeSourceId);
        _store.ListFor<ProjectKnowledgeSource>().Single().ArchivedTime = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var documents = _store.Documents.ToList();
        var chunks = _store.Chunks.ToList();

        var result = await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));

        result.KnowledgeSourceGone.Should().BeTrue();
        result.Should().BeEquivalentTo(new ImportedDocumentWriteResult(0, 0, 0, 0, 0) { KnowledgeSourceGone = true });
        _store.SaveCount.Should().Be(0);
        _store.Documents.Should().Equal(documents, "the complete set would otherwise archive page 100 and add page 101");
        _store.Documents.Single().ArchivedTime.Should().BeNull();
        _store.Chunks.Should().Equal(chunks);
        _indexer.Verify(x => x.ReindexImportedDocumentsAsync(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task AWriteForAKnowledgeSourceOfAnotherProject_OrOneThatIsGone_WritesNothing()
    {
        _store.ListFor<ProjectKnowledgeSource>().Single().ProjectId = ProjectId + 1;

        var ofAnotherProject = await WriteAsync(Complete(Page("101", "Text.")));

        _store.ListFor<ProjectKnowledgeSource>().Clear();
        var gone = await WriteAsync(new ImportedDocumentSet(SourceKey, [], ImportedDocumentRemoval.PartialSet) { RemovePaths = ["101"] });

        ofAnotherProject.KnowledgeSourceGone.Should().BeTrue();
        gone.KnowledgeSourceGone.Should().BeTrue("the set's source key names the source even without a document");
        _store.SaveCount.Should().Be(0);
        _store.Documents.Should().BeEmpty();
    }

    [Test]
    public async Task AWriteUnderAReservedSourceKeyThatNamesNoSource_IsRefused()
    {
        var act = () => WriteAsync(new ImportedDocumentSet("Confluence:wiki", [], ImportedDocumentRemoval.PartialSet));

        await act.Should().ThrowAsync<ArgumentException>();
        _store.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task FirstWrite_AddsEveryDocument_WithItsChunks_InOneSave_AndReindexesOnce()
    {
        var result = await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", "Claims live elsewhere.")));

        result.Should().BeEquivalentTo(new { Added = 2, Updated = 0, Unchanged = 0, Removed = 0 });
        _store.SaveCount.Should().Be(1, "one write is one unit of work");
        _store.Documents.Select(x => x.Path).Should().BeEquivalentTo(["101", "102"]);
        _store.Documents.Should().OnlyContain(x => x.ProjectId == ProjectId && x.SourceKey == SourceKey && x.ArchivedTime == null);
        _store.Chunks.Should().NotBeEmpty();
        _store.Chunks.Should().OnlyContain(x => x.ProjectId == ProjectId && x.SourceSectionId == 0 && x.ImportedDocumentId != null);
        result.ChunksWritten.Should().Be(_store.Chunks.Count);
        result.ReindexFailed.Should().BeFalse();
        _indexer.Verify(x => x.ReindexImportedDocumentsAsync(ProjectId, It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task AReindexTheCallerCancelsAfterTheSave_DoesNotFailTheCommittedWrite_AndIsReported()
    {
        using var cancellation = new CancellationTokenSource();
        _indexer
            .Setup(x => x.ReindexImportedDocumentsAsync(ProjectId, It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromException(new OperationCanceledException(cancellation.Token));
            });

        var result = await CreateWriter().WriteAsync(ProjectId, [Complete(Page("101", "Loans are paid monthly."))], cancellation.Token);

        result.Should().BeEquivalentTo(new { Added = 1, Updated = 0, Unchanged = 0, Removed = 0, ReindexFailed = true });
        _store.SaveCount.Should().Be(1, "the documents were saved before the re-index");
        _store.Documents.Select(x => x.Path).Should().Equal("101");
    }

    [Test]
    public async Task AReindexThatFails_DoesNotFailTheWrite_AndIsReported()
    {
        // A timed-out HTTP call surfaces as a cancellation the caller did not ask for: a failure, not a cancellation.
        _indexer
            .SetupSequence(x => x.ReindexImportedDocumentsAsync(ProjectId, It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("embedding endpoint at host-a refused"))
            .ThrowsAsync(new TaskCanceledException("timed out"));

        var failed = await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));
        var timedOut = await WriteAsync(Complete(Page("101", "Loans are paid weekly.")));

        failed.ReindexFailed.Should().BeTrue();
        timedOut.ReindexFailed.Should().BeTrue();
        _store.SaveCount.Should().Be(2);
    }

    [Test]
    public async Task KnowledgeSourceFields_AreStored_AndTheHashDefaultsToTheContentsSha256()
    {
        var modified = new DateTime(2026, 11, 30, 8, 15, 0, DateTimeKind.Utc);
        var page = Page("101", "Loans are paid monthly.", version: "4") with
        {
            FrontmatterJson = """{"labels":["loans"]}""",
            SourceModifiedTime = modified
        };

        await WriteAsync(Complete(page));

        var stored = _store.Documents.Single();
        stored.Title.Should().Be("Page 101");
        stored.Content.Should().Be("Loans are paid monthly.");
        stored.FrontmatterJson.Should().Be("""{"labels":["loans"]}""");
        stored.KnowledgeSourceId.Should().Be(KnowledgeSourceId);
        stored.SourceUrl.Should().Be("https://wiki.example.com/pages/101");
        stored.SourceVersion.Should().Be("4");
        stored.SourceModifiedTime.Should().Be(modified);
        stored.ContentHash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("Loans are paid monthly."))));
    }

    [Test]
    public async Task GivenContentHash_IsStoredAsGiven()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly.") with { ContentHash = "raw-file-hash" }));

        _store.Documents.Single().ContentHash.Should().Be("raw-file-hash");
    }

    [Test]
    public async Task UnchangedDocument_IsNotRewritten_AndKeepsItsChunks_WithoutSaveOrReindex()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", "Claims live elsewhere.")));
        var chunkIds = _store.Chunks.Select(x => x.Id).ToList();
        var importedTimes = _store.Documents.Select(x => x.ImportedTime).ToList();
        _indexer.Invocations.Clear();

        var result = await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", "Claims live elsewhere.")));

        result.Should().BeEquivalentTo(new ImportedDocumentWriteResult(0, 0, 2, 0, 0));
        _store.SaveCount.Should().Be(1, "an unchanged write must not save");
        _store.Chunks.Select(x => x.Id).Should().Equal(chunkIds);
        _store.Documents.Select(x => x.ImportedTime).Should().Equal(importedTimes);
        _indexer.Verify(x => x.ReindexImportedDocumentsAsync(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task SecondWrite_CountsAddedUpdatedAndUnchanged()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", "Claims live elsewhere.")));

        var result = await WriteAsync(Complete(
            Page("101", "Loans are paid monthly."),
            Page("102", "Claims moved to the ledger.", version: "2"),
            Page("103", "Merchants get paid up front.")));

        result.Should().BeEquivalentTo(new { Added = 1, Updated = 1, Unchanged = 1, Removed = 0 });
        _store.Documents.Should().HaveCount(3);
        _store.Documents.Single(x => x.Path == "102").Content.Should().Be("Claims moved to the ledger.");
    }

    [Test]
    public async Task ChangedDocument_OnlyItsChunksAndVectorsAreRebuilt()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", "Claims live elsewhere.")));
        var changed = _store.Documents.Single(x => x.Path == "101");
        var untouched = _store.Documents.Single(x => x.Path == "102");
        var staleChunk = _store.Chunks.First(x => x.ImportedDocumentId == changed.Id);
        var untouchedChunkIds = _store.Chunks.Where(x => x.ImportedDocumentId == untouched.Id).Select(x => x.Id).ToList();
        _store.Embeddings.Add(new McpEmbedding { Id = 1, ProjectId = ProjectId, OwnerType = McpEmbeddingOwnerType.DocChunk, OwnerId = staleChunk.Id, EmbeddingBytes = [], Model = "m" });
        _store.Embeddings.Add(new McpEmbedding { Id = 2, ProjectId = ProjectId, OwnerType = McpEmbeddingOwnerType.DocChunk, OwnerId = untouchedChunkIds[0], EmbeddingBytes = [], Model = "m" });
        _indexer.Invocations.Clear();

        var result = await WriteAsync(Complete(Page("101", "Investors fund the loans.", version: "2"), Page("102", "Claims live elsewhere.")));

        result.Should().BeEquivalentTo(new { Added = 0, Updated = 1, Unchanged = 1, Removed = 0 });
        changed.SourceVersion.Should().Be("2");
        _store.Chunks.Should().NotContain(x => x.Id == staleChunk.Id);
        _store.Chunks.Where(x => x.ImportedDocumentId == changed.Id).Should().ContainSingle(x => x.ChunkText.Contains("Investors"));
        _store.Chunks.Where(x => x.ImportedDocumentId == untouched.Id).Select(x => x.Id).Should().Equal(untouchedChunkIds);
        _store.Embeddings.Select(x => x.Id).Should().Equal([2], "only the changed document's vectors are dropped");
        _indexer.Verify(x => x.ReindexImportedDocumentsAsync(ProjectId, It.Is<IReadOnlyCollection<int>>(y => y.SequenceEqual(new[] { changed.Id })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task NewSourceVersion_RewritesTheDocument_EvenWithTheSameContent()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly.", version: "1")));

        var result = await WriteAsync(Complete(Page("101", "Loans are paid monthly.", version: "2")));

        result.Updated.Should().Be(1);
        _store.Documents.Single().SourceVersion.Should().Be("2");
    }

    [Test]
    public async Task CompleteSet_ArchivesMissingDocumentsOfItsSourceKey_AndDropsTheirChunks()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", "Claims live elsewhere.")));
        var missing = _store.Documents.Single(x => x.Path == "102");

        var result = await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));

        result.Should().BeEquivalentTo(new { Added = 0, Updated = 0, Unchanged = 1, Removed = 1 });
        missing.ArchivedTime.Should().NotBeNull();
        _store.Chunks.Should().NotContain(x => x.ImportedDocumentId == missing.Id);
        _store.Documents.Single(x => x.Path == "101").ArchivedTime.Should().BeNull();
    }

    // A set that leaves out documents over a chunk budget: the one over it is not written and is counted, the others of
    // the same write are, and nothing fails. Measured under the writer's settings (5 sentences a chunk, 1 shared).
    [Test]
    public async Task ADocumentOverTheChunkBudget_IsLeftOutAndCounted_AndTheOthersAreWritten()
    {
        var budget = new ImportedDocumentChunkBudget(MaxChunks: 2, MaxCharacters: 10_000);
        var set = Complete(Page("101", "Loans are paid monthly."), Page("102", Sentences(13)), Page("103", Sentences(9))) with { LeaveOutOver = budget };

        var result = await WriteAsync(set);

        result.Should().BeEquivalentTo(new { Added = 2, Updated = 0, Unchanged = 0, Removed = 0, LeftOutForChunks = 1 });
        _store.Documents.Select(x => x.Path).Should().BeEquivalentTo(["101", "103"], "13 sentences make 3 chunks, 9 make 2");
        _store.Chunks.Should().HaveCount(3);
    }

    [Test]
    public async Task ADocumentWhoseChunksHoldTooManyCharactersTogether_IsLeftOut()
    {
        var budget = new ImportedDocumentChunkBudget(MaxChunks: 100, MaxCharacters: 30);
        var set = Complete(Page("101", "Loans are paid monthly."), Page("102", Sentences(9))) with { LeaveOutOver = budget };

        var result = await WriteAsync(set);

        result.LeftOutForChunks.Should().Be(1, "9 sentences of 3 characters make two chunks of 19 characters each, the shared sentence counted twice");
        _store.Documents.Select(x => x.Path).Should().Equal("101");
    }

    // A stored document whose new version passes the budget stays as it was, text and chunks: a complete set does not
    // archive it, and it is counted as left out, not as unchanged.
    [Test]
    public async Task AStoredDocumentWhoseNewVersionIsOverTheChunkBudget_IsKeptAsItWas_AlsoUnderACompleteSet()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", "Claims live elsewhere.")));
        var kept = _store.Documents.Single(x => x.Path == "102");
        var savesBefore = _store.SaveCount;
        var budget = new ImportedDocumentChunkBudget(MaxChunks: 2, MaxCharacters: 10_000);

        var result = await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", Sentences(13), version: "2")) with { LeaveOutOver = budget });

        result.Should().BeEquivalentTo(new { Added = 0, Updated = 0, Unchanged = 1, Removed = 0, LeftOutForChunks = 1 });
        kept.ArchivedTime.Should().BeNull();
        kept.Content.Should().Be("Claims live elsewhere.");
        kept.SourceVersion.Should().Be("1");
        _store.Chunks.Where(x => x.ImportedDocumentId == kept.Id).Should().ContainSingle();
        _store.SaveCount.Should().Be(savesBefore, "nothing changed, so nothing is saved");
    }

    [Test]
    public void TheSyncedChunkBudget_HoldsAnOrdinaryDocument_AndRefusesOneOfTooManySentences()
    {
        var budget = ImportedDocumentChunkBudget.Synced;

        budget.Should().Be(new ImportedDocumentChunkBudget(20_000, 32L * 1024 * 1024));
        budget.Holds(Sentences(80_000), 5, 1).Should().BeTrue("80,000 sentences make exactly 20,000 chunks");
        budget.Holds(Sentences(80_005), 5, 1).Should().BeFalse();
        budget.Holds(Sentences(80_000), 50, 49).Should().BeFalse("under the largest overlap every sentence starts a chunk");
    }

    [Test]
    public async Task CompleteEmptySet_NeverTouchesAnotherSourceKeyOrAnotherProject()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));
        var hostDocument = Seed(ProjectId, HostSourceKey, "101");
        var otherProjectDocument = Seed(99, SourceKey, "101");

        var result = await WriteAsync(new ImportedDocumentSet(SourceKey, [], ImportedDocumentRemoval.CompleteSet));

        result.Removed.Should().Be(1);
        _store.Documents.Single(x => x.ProjectId == ProjectId && x.SourceKey == SourceKey).ArchivedTime.Should().NotBeNull();
        hostDocument.ArchivedTime.Should().BeNull();
        otherProjectDocument.ArchivedTime.Should().BeNull();
        _store.Chunks.Where(x => x.ImportedDocumentId == hostDocument.Id).Should().ContainSingle();
        _store.Chunks.Where(x => x.ImportedDocumentId == otherProjectDocument.Id).Should().ContainSingle();
    }

    [Test]
    public async Task SameKeyAndPath_InAnotherSourceOrProject_IsNeverMatchedOrRewritten()
    {
        var hostDocument = Seed(ProjectId, HostSourceKey, "101");
        var otherProjectDocument = Seed(99, SourceKey, "101");

        var result = await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));

        result.Added.Should().Be(1, "a document of another source or project is not this source's document");
        hostDocument.Title.Should().Be("Seeded");
        hostDocument.KnowledgeSourceId.Should().BeNull();
        otherProjectDocument.Title.Should().Be("Seeded");
        _store.Documents.Should().HaveCount(3);
    }

    [Test]
    public async Task PartialSet_RemovesNothing()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", "Claims live elsewhere.")));
        var unlisted = _store.Documents.Single(x => x.Path == "102");
        var unlistedChunkIds = _store.Chunks.Where(x => x.ImportedDocumentId == unlisted.Id).Select(x => x.Id).ToList();

        var result = await WriteAsync(new ImportedDocumentSet(
            SourceKey,
            [Page("101", "Investors fund the loans.", version: "2")],
            ImportedDocumentRemoval.PartialSet));

        result.Should().BeEquivalentTo(new { Added = 0, Updated = 1, Unchanged = 0, Removed = 0 });
        unlisted.ArchivedTime.Should().BeNull();
        _store.Chunks.Where(x => x.ImportedDocumentId == unlisted.Id).Select(x => x.Id).Should().Equal(unlistedChunkIds);
    }

    [Test]
    public async Task RemovePaths_ArchivesOnlyThoseDocumentsOfItsSourceKey()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly."), Page("102", "Claims live elsewhere."), Page("103", "Merchants get paid up front.")));
        var hostDocument = Seed(ProjectId, HostSourceKey, "102");
        var gone = _store.Documents.Single(x => x.SourceKey == SourceKey && x.Path == "102");

        var result = await WriteAsync(new ImportedDocumentSet(SourceKey, [], ImportedDocumentRemoval.PartialSet)
        {
            RemovePaths = ["102", "999"]
        });

        result.Should().BeEquivalentTo(new { Added = 0, Updated = 0, Unchanged = 0, Removed = 1 });
        gone.ArchivedTime.Should().NotBeNull();
        _store.Chunks.Should().NotContain(x => x.ImportedDocumentId == gone.Id);
        gone.Content.Should().Be("Claims live elsewhere.", "only a set that asks for it wipes what it archives");
        _store.Documents
            .Where(x => x.SourceKey == SourceKey)
            .Where(x => x.Path != "102")
            .Should().OnlyContain(x => x.ArchivedTime == null);
        hostDocument.ArchivedTime.Should().BeNull("a removal names paths of its own source key only");
    }

    [Test]
    public async Task ArchivedDocument_ThatReturns_IsRestoredInsteadOfInserted()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));
        var document = _store.Documents.Single();
        await WriteAsync(new ImportedDocumentSet(SourceKey, [], ImportedDocumentRemoval.CompleteSet));

        var result = await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));

        result.Updated.Should().Be(1);
        _store.Documents.Should().ContainSingle();
        document.ArchivedTime.Should().BeNull();
        _store.Chunks.Should().Contain(x => x.ImportedDocumentId == document.Id);
    }

    [Test]
    public async Task InvalidSets_AreRefused_BeforeAnythingIsRead()
    {
        var noMode = () => WriteAsync(new ImportedDocumentSet(SourceKey, [Page("101", "Text.")], default));
        var writeAndRemove = () => WriteAsync(new ImportedDocumentSet(SourceKey, [Page("101", "Text.")], ImportedDocumentRemoval.PartialSet) { RemovePaths = ["101"] });
        var sameKeyTwice = () => WriteAsync(Complete(Page("Guide", "Text."), Page("guide", "Text.")));

        await noMode.Should().ThrowAsync<ArgumentException>().WithMessage("*removal mode*");
        await writeAndRemove.Should().ThrowAsync<ArgumentException>().WithMessage("*both to write and to remove*");
        await sameKeyTwice.Should().ThrowAsync<ArgumentException>().WithMessage("*same source key and path*");
        _store.Documents.Should().BeEmpty();
        _store.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task AHostsWrite_StagesOneEvent_WithIdsAndCountsOnly_InTheSameSave()
    {
        Seed(ProjectId, OwnSourceKey, "old-page");

        await WriteAsync(new ImportedDocumentSet(OwnSourceKey, [HostPage("a", "Text of a."), HostPage("b", "Text of b.")], ImportedDocumentRemoval.CompleteSet));

        var recorded = _audit.Single(OwnSourceKey, "old-page", "Title of a", "Text of a");
        recorded.Action.Should().Be(SecurityAuditActions.DocumentsImported);
        recorded.ProjectId.Should().Be(ProjectId);
        recorded.ResourceType.Should().Be(SecurityAuditResources.Project);
        _audit.Ways.Should().Equal("staged");
        _store.SaveCount.Should().Be(1);
        using var details = JsonDocument.Parse(recorded.DetailsJson!);
        details.RootElement.GetProperty("fromExposeDocs").GetBoolean().Should().BeFalse();
        details.RootElement.GetProperty("knowledgeSourceIds").GetArrayLength().Should().Be(0);
        details.RootElement.GetProperty("sets").GetInt32().Should().Be(1);
        details.RootElement.GetProperty("added").GetInt32().Should().Be(2);
        details.RootElement.GetProperty("updated").GetInt32().Should().Be(0);
        details.RootElement.GetProperty("unchanged").GetInt32().Should().Be(0);
        details.RootElement.GetProperty("removed").GetInt32().Should().Be(1);
        details.RootElement.GetProperty("overChunkLimit").GetInt32().Should().Be(0);
    }

    [Test]
    public async Task AWriteThatOnlyArchives_OrOnlyChangesAnAudience_IsRecorded_AndOneThatChangesNothingIsNot()
    {
        await WriteAsync(new ImportedDocumentSet(OwnSourceKey, [HostPage("a", "Text.")], ImportedDocumentRemoval.PartialSet));
        await WriteAsync(new ImportedDocumentSet(OwnSourceKey, [HostPage("a", "Text.")], ImportedDocumentRemoval.PartialSet));
        _audit.Of(SecurityAuditActions.DocumentsImported).Should().ContainSingle("the second write changed nothing");

        await WriteAsync(new ImportedDocumentSet(OwnSourceKey, [HostPage("a", "Text.") with { HostAudience = DocumentAudience.Public }], ImportedDocumentRemoval.PartialSet));
        await WriteAsync(new ImportedDocumentSet(OwnSourceKey, [], ImportedDocumentRemoval.CompleteSet));

        var events = _audit.Of(SecurityAuditActions.DocumentsImported);
        events.Should().HaveCount(3);
        events[1].DetailsJson.Should().Contain("\"updated\":1").And.Contain("\"removed\":0");
        events[2].DetailsJson.Should().Contain("\"updated\":0").And.Contain("\"removed\":1");
    }

    [Test]
    public async Task AWriteForAKnowledgeSource_NamesItsIdInTheEvent()
    {
        await WriteAsync(Complete(Page("101", "Loans are paid monthly.")));

        _audit.Single(SourceKey, "Loans are paid").DetailsJson.Should().Contain($"\"knowledgeSourceIds\":[{KnowledgeSourceId}]");
    }

    [TestCase("docs:dir:docs/wiki")]
    [TestCase("DOCS:Dir:docs/wiki")]
    [TestCase("docs:res:Some.Assembly:docs/")]
    public async Task AHostsWriteUnderAnExposeDocsKey_IsRefused_BeforeAnythingIsRead(string sourceKey)
    {
        var existing = Seed(ProjectId, sourceKey, "a");
        var write = () => WriteAsync(new ImportedDocumentSet(sourceKey, [HostPage("a", "Text.")], ImportedDocumentRemoval.PartialSet));
        var archive = () => WriteAsync(new ImportedDocumentSet(sourceKey, [], ImportedDocumentRemoval.CompleteSet));

        // The message says why and never repeats the key (§1.11).
        (await write.Should().ThrowAsync<ArgumentException>().WithMessage("*belong to ExposeDocs*")).Which.Message.Should().NotContain("wiki").And.NotContain("Some.Assembly");
        await archive.Should().ThrowAsync<ArgumentException>().WithMessage("*belong to ExposeDocs*");

        existing.Title.Should().Be("Seeded");
        existing.ArchivedTime.Should().BeNull();
        _store.SaveCount.Should().Be(0);
        _audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task HostDocsSync_ArchivesAnUnregisteredHostSource_AndNeverTouchesKnowledgeSourceDocuments()
    {
        var root = Path.Combine(Path.GetTempPath(), "beacon-docs-writer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "docs", "wiki"));
        try
        {
            File.WriteAllText(Path.Combine(root, "docs", "wiki", "README.md"), "# Netgiro\n\nA consumer financing platform.");
            _store.Projects.Add(new Project { Id = ProjectId, Name = "Netgiro", HostManagedKey = HostProjectResolver.KeyFor("Netgiro") });
            var unregistered = Seed(ProjectId, "docs:dir:docs/runbooks", "deploy.md");
            var page = Seed(ProjectId, SourceKey, "101", KnowledgeSourceId);
            var options = new HostDocsOptions { ProjectName = "Netgiro" };
            options.FromDirectory("docs/wiki");
            var factory = _store.Factory().Object;
            var synchronizer = new HostDocsSynchronizer(
                factory,
                new HostProjectResolver(factory, NullLogger<HostProjectResolver>.Instance),
                [new HostDocsRegistration(options)],
                CreateWriter(),
                root,
                NullLogger<HostDocsSynchronizer>.Instance);

            var outcome = (await synchronizer.SyncAllAsync(CancellationToken.None)).Single();

            outcome.Should().BeEquivalentTo(new { ProjectId, Added = 1, Updated = 0, Archived = 1, Unchanged = 0 });
            _store.SaveCount.Should().Be(1, "the whole project is still one unit of work");
            unregistered.ArchivedTime.Should().NotBeNull("a host source that is no longer registered is archived, as before");
            _store.Chunks.Should().NotContain(x => x.ImportedDocumentId == unregistered.Id);
            page.ArchivedTime.Should().BeNull("knowledge source documents are not host documents");
            _store.Chunks.Where(x => x.ImportedDocumentId == page.Id).Should().ContainSingle();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task EveryWrittenDocument_CarriesItsCanonicalPath_AlsoWhenOnlyTheCaseOfItsPathChanged()
    {
        await WriteAsync(Partial(Page("\u00E4rger.md", "First.")));
        await WriteAsync(Partial(Page("\u00C4RGER.md", "First.")));

        var document = _store.Documents.Should().ContainSingle("a path that differs in case only is the same document").Subject;
        document.Path.Should().Be("\u00C4RGER.md");
        document.CanonicalPath.Should().Be("\u00C4RGER.MD");
    }

    // Stored before the canonical path was recorded: a letter outside ASCII is the case the migration leaves to the writer.
    [Test]
    public async Task ADocumentStoredWithoutACanonicalPath_IsStillFound_AndItsSourcesRowsAreFilled()
    {
        var archived = Seed(ProjectId, SourceKey, "\u00C4rger.md", KnowledgeSourceId);
        archived.Archive();
        var other = Seed(ProjectId, SourceKey, "\u00D6l.md", KnowledgeSourceId);
        var otherSource = Seed(ProjectId, HostSourceKey, "\u00D6l.md");

        var result = await WriteAsync(Partial(Page("\u00E4RGER.md", "Back again.")));

        result.Should().Be(new ImportedDocumentWriteResult(0, 1, 0, 0, 1));
        archived.ArchivedTime.Should().BeNull("the returning document un-archives its row");
        archived.CanonicalPath.Should().Be("\u00C4RGER.MD");
        other.CanonicalPath.Should().Be("\u00D6L.MD", "the next write need not read it");
        other.Content.Should().Be("Seeded content.");
        otherSource.CanonicalPath.Should().BeNull("a write touches its own source only");
    }

    [Test]
    public async Task AWrite_FillsABoundedNumberOfCanonicalPaths_AndFindsTheOthersMeanwhile()
    {
        var stored = Enumerable.Range(0, ImportedDocumentWriter.MaxCanonicalPathsPerWrite + 1)
            .Select(x => Seed(ProjectId, SourceKey, $"\u00D6l/{x}.md", KnowledgeSourceId))
            .ToList();

        var result = await WriteAsync(new ImportedDocumentSet(SourceKey, [], ImportedDocumentRemoval.PartialSet)
        {
            RemovePaths = [stored[^1].Path.ToLowerInvariant()]
        });

        result.Removed.Should().Be(1);
        stored[^1].ArchivedTime.Should().NotBeNull("found although it is not filled yet");
        stored.Count(x => x.CanonicalPath == null).Should().Be(1);

        await WriteAsync(new ImportedDocumentSet(SourceKey, [], ImportedDocumentRemoval.PartialSet) { RemovePaths = ["none.md"] });

        stored.Should().OnlyContain(x => x.CanonicalPath != null);
    }

    // U+017F upper-cases to S, but the writer compares it as a letter of its own: the lookup narrows, it does not decide.
    [Test]
    public async Task PathsThatShareACanonicalPathButDiffer_StayTwoDocuments()
    {
        await WriteAsync(Partial(Page("sum.md", "First.")));
        var result = await WriteAsync(Partial(Page("\u017Fum.md", "Second.")));

        result.Added.Should().Be(1);
        _store.Documents.Select(x => x.Path).Should().Equal("sum.md", "\u017Fum.md");
        _store.Documents.Select(x => x.CanonicalPath).Distinct().Should().ContainSingle();
    }

    [Test]
    public async Task ASetOfMorePathsThanOneLookupNames_FindsEveryDocument()
    {
        var paths = Enumerable.Range(0, (2 * ImportedDocumentWriter.PathsPerLookup) + 1)
            .Select(x => $"doc-{x}.md")
            .ToList();
        await WriteAsync(Partial(paths.Select(x => Page(x, "Text.")).ToArray()));

        var result = await WriteAsync(new ImportedDocumentSet(SourceKey, [], ImportedDocumentRemoval.PartialSet)
        {
            RemovePaths = paths.Select(x => x.ToUpperInvariant()).ToList()
        });

        result.Removed.Should().Be(paths.Count);
        _store.Documents.Should().OnlyContain(x => x.ArchivedTime != null);
    }

    // Two documents of 10 bytes each are live: what is archived does not count, and a replaced document counts once.
    [TestCase("b.md", 2, 20, true, Description = "replacing a live document of a full source")]
    [TestCase("gone.md", 2, 1000, false, Description = "a returning document is one more")]
    [TestCase("c.md", 2, 1000, false, Description = "a new document is one more")]
    [TestCase("c.md", 3, 29, false, Description = "a byte over the limit")]
    [TestCase("gone.md", 3, 30, true, Description = "exactly at both limits")]
    [TestCase("b.md", 1, 5, true, Description = "a source over lowered limits that does not grow")]
    public async Task Limits_CountTheLiveDocumentsAndBytesOfTheSource(string path, int maxDocuments, long maxBytes, bool accepted)
    {
        foreach (var (stored, live) in new[] { ("a.md", true), ("b.md", true), ("gone.md", false), ("gone-too.md", false) })
        {
            var document = Seed(ProjectId, SourceKey, stored, KnowledgeSourceId);
            document.CanonicalPath = ImportedDocumentPath.Canonical(stored);
            document.ContentBytes = live ? 10 : 1_000_000;
            if (!live)
            {
                document.Archive();
            }
        }

        Seed(ProjectId, HostSourceKey, "other.md").ContentBytes = 1_000_000;
        var write = () => WriteAsync(Partial(Page(path, "Ten bytes.")) with { Limits = new ImportedDocumentLimits(maxDocuments, maxBytes) });

        if (accepted)
        {
            (await write()).KnowledgeSourceGone.Should().BeFalse();

            return;
        }

        await write.Should().ThrowAsync<BeaconValidationException>();
    }

    // The real writer against captured commands on both providers: under the source's row it asks for sums and for the paths
    // it names, and no command reads the source's documents without one of them.
    [TestCase(false)]
    [TestCase(true)]
    public async Task AWriteOfAPartialSet_NeverReadsEveryDocumentOfItsSource(bool sqlServer)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture())
            .ThenRowsAffected(1)
            .ThenNoRows()
            .ThenNoRows()
            .ThenNoRows()
            .ThenNoRows();
        var set = new ImportedDocumentSet(SourceKey, [], ImportedDocumentRemoval.PartialSet)
        {
            RemovePaths = ["docs/\u00E4.md"],
            Limits = new ImportedDocumentLimits(10, 1000)
        };

        await CreateWriter(capture.Factory()).WriteAsync(ProjectId, [set], CancellationToken.None);

        var canonicalPath = sqlServer ? "[CanonicalPath]" : "canonical_path";
        capture.Commands.Should().HaveCount(5);
        capture.Commands[1].Should().Contain("GROUP BY").And.ContainEquivalentOf("sum(", "the database adds up")
            .And.Contain(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
        capture.Commands[2].Should().Contain($"{canonicalPath} IS NULL");
        capture.Commands[3].Should().MatchRegex($@"{Regex.Escape(canonicalPath)} (?:= ANY \(|= |IN \()@\w+");
        capture.CommandParameters[3].Values
            .SelectMany(x => x is IEnumerable<string> list ? list : [x as string])
            .Should().Contain("DOCS/\u00C4.MD");
        capture.Commands[4].Should().NotContain(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL", "a returning document un-archives its row");
        foreach (var command in capture.Commands.Skip(2).Take(2))
        {
            command.Should().NotContain(sqlServer ? "[Content]" : ".content,").And.NotContain(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
        }
    }

    [Test]
    public void SourceKeyScopedRead_Translates()
    {
        // The writer's read, as written in ImportedDocumentWriter.WriteAsync: project first, then the set's source keys
        // compared lower-cased (the case-insensitive scope is narrowed again in memory).
        var loweredSourceKeys = new List<string> { "confluence:12", "docs:dir:docs/wiki" };
        using var npgsql = NpgsqlTestContext.Create();
        using var sqlServer = SqlServerTestContext.Create();

        var postgres = npgsql.ProjectImportedDocuments
            .IgnoreQueryFilters()
            .Where(x => x.ProjectId == ProjectId)
            .Where(x => loweredSourceKeys.Contains(x.SourceKey.ToLower()))
            .ToQueryString();

        var sqlServerSql = sqlServer.ProjectImportedDocuments
            .IgnoreQueryFilters()
            .Where(x => x.ProjectId == ProjectId)
            .Where(x => loweredSourceKeys.Contains(x.SourceKey.ToLower()))
            .ToQueryString();

        postgres.Should().Contain("lower(p.source_key)").And.Contain("p.project_id = 7").And.NotContain("archived_time IS NULL");
        sqlServerSql.Should().Contain("LOWER([p].[SourceKey])").And.Contain("[p].[ProjectId] = 7");
    }

    private static ImportedDocumentSet Complete(params ImportedDocumentInput[] documents)
    {
        return new ImportedDocumentSet(SourceKey, documents, ImportedDocumentRemoval.CompleteSet);
    }

    private static ImportedDocumentSet Partial(params ImportedDocumentInput[] documents)
    {
        return new ImportedDocumentSet(SourceKey, documents, ImportedDocumentRemoval.PartialSet);
    }

    private static string Sentences(int count)
    {
        return string.Join(" ", Enumerable.Repeat("Ab.", count));
    }

    private static ImportedDocumentInput Page(string pageId, string content, string version = "1")
    {
        return new ImportedDocumentInput(pageId, $"Page {pageId}", content, null)
        {
            KnowledgeSourceId = KnowledgeSourceId,
            SourceUrl = $"https://wiki.example.com/pages/{pageId}",
            SourceVersion = version
        };
    }

    private static ImportedDocumentInput HostPage(string path, string content)
    {
        return new ImportedDocumentInput(path, $"Title of {path}", content, null);
    }

    private ProjectImportedDocument Seed(int projectId, string sourceKey, string path, int? knowledgeSourceId = null)
    {
        var document = new ProjectImportedDocument
        {
            Id = _store.NextId(),
            ProjectId = projectId,
            SourceKey = sourceKey,
            Path = path,
            Title = "Seeded",
            ContentHash = "seeded",
            Content = "Seeded content.",
            KnowledgeSourceId = knowledgeSourceId
        };
        _store.Documents.Add(document);
        _store.Chunks.Add(new McpDocChunk
        {
            Id = _store.NextId(),
            ProjectId = projectId,
            ImportedDocumentId = document.Id,
            ChunkText = "Seeded content.",
            SortOrder = 0
        });

        return document;
    }

    private Task<ImportedDocumentWriteResult> WriteAsync(ImportedDocumentSet set)
    {
        return CreateWriter().WriteAsync(ProjectId, [set], CancellationToken.None);
    }

    private ImportedDocumentWriter CreateWriter(IDbContextFactory<BeaconContext>? contextFactory = null)
    {
        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetEffectiveSettingsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpSettingsData { DocChunkWindowSentences = 5, DocChunkOverlapSentences = 1 });

        return new ImportedDocumentWriter(contextFactory ?? _store.Factory().Object, settings.Object, _audit, NullLogger<ImportedDocumentWriter>.Instance, _indexer.Object);
    }
}
