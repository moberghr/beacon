using System.Text;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostDocs;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// Pushing and archiving a document, over the real writer: only an API key the source names, limited to the source's
/// project alone, may write; the lock, a disabled source, the limits and the input rules refuse with nothing written; and
/// each change records one event with ids, an outcome and a size only.
/// </summary>
[TestFixture]
public class PushDocumentHandlersTests
{
    private const int ProjectId = 7;
    private const int SourceId = 12;
    private const int ListedKey = 40;
    private const string Key = "sentinel-crm";
    private const string Path = "guides/sentinel-path.md";
    private const string Title = "Sentinel title";
    private const string Content = "Sentinel body. Loans are paid monthly.";
    private const string Link = "https://sentinel.example.com/loans";

    private DocsStore _store = null!;
    private Mock<IDocChunkIndexingService> _indexer = null!;
    private KnowledgeSourceOptions _options = null!;
    private RecordingSecurityAudit _audit = null!;
    private BeaconActor _actor = null!;

    private McpSettingsData _chunking = null!;

    [SetUp]
    public void SetUp()
    {
        _chunking = new McpSettingsData { DocChunkWindowSentences = 5, DocChunkOverlapSentences = 1 };
        _store = new DocsStore();
        _indexer = new Mock<IDocChunkIndexingService>();
        _options = new KnowledgeSourceOptions { Push = { Enabled = true } };
        _audit = new RecordingSecurityAudit();
        _actor = ApiKey(ListedKey, ProjectId);
        Source(SourceId, ProjectId, Key, ListedKey);
    }

    [Test]
    public async Task APush_AddsTheDocument_WithItsChunks_AndRecordsIdsOutcomeAndSizeOnly()
    {
        var result = await PushAsync();

        var document = _store.Documents.Should().ContainSingle().Subject;
        result.Should().Be(new PushDocumentResult(document.Id, PushDocumentOutcomes.Added, false, false));
        document.ProjectId.Should().Be(ProjectId);
        document.SourceKey.Should().Be($"push:{SourceId}");
        document.KnowledgeSourceId.Should().Be(SourceId, "a document with a source is served to agents as external text");
        document.Path.Should().Be(Path);
        document.Title.Should().Be(Title);
        document.Content.Should().Be(Content);
        document.ContentBytes.Should().Be(Encoding.UTF8.GetByteCount(Content));
        document.SourceUrl.Should().Be(Link);
        _store.Chunks.Should().NotBeEmpty().And.OnlyContain(x => x.ImportedDocumentId == document.Id);
        _store.SaveCount.Should().Be(1);

        var auditEvent = _audit.Single("sentinel", "Loans are paid", "ext-owner");
        auditEvent.Action.Should().Be(SecurityAuditActions.DocumentPushed);
        auditEvent.ResourceType.Should().Be(SecurityAuditResources.KnowledgeSource);
        auditEvent.ResourceId.Should().Be($"{SourceId}");
        auditEvent.ProjectId.Should().Be(ProjectId);
        auditEvent.DetailsJson.Should().Contain($"\"documentId\":{document.Id}")
            .And.Contain($"\"bytes\":{document.ContentBytes}")
            .And.Contain("\"outcome\":\"Added\"");
    }

    [Test]
    public async Task PushingTheSameDocumentAgain_ChangesAndRecordsNothing()
    {
        var first = await PushAsync();

        var again = await PushAsync();

        again.Should().Be(new PushDocumentResult(first.DocumentId, PushDocumentOutcomes.Unchanged, false, false));
        _store.SaveCount.Should().Be(1);
        _audit.Events.Should().ContainSingle();
    }

    [Test]
    public async Task PushingTheSameDocumentAgain_SaysItIsStillPending_UntilItsChunksHaveVectors()
    {
        _indexer.Setup(x => x.StoredModelFingerprint).Returns(string.Empty);
        _indexer.Setup(x => x.IndexesProjectAsync(ProjectId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        await PushAsync();

        (await PushAsync()).IndexingPending.Should().BeTrue();

        foreach (var chunk in _store.Chunks)
        {
            _store.Embeddings.Add(new McpEmbedding { ProjectId = ProjectId, OwnerType = McpEmbeddingOwnerType.DocChunk, OwnerId = chunk.Id, EmbeddingBytes = [1], Model = CurrentEmbedding.Model, EmbeddingVersion = CurrentEmbedding.Version });
        }

        (await PushAsync()).IndexingPending.Should().BeFalse();
    }

    [Test]
    public async Task PushingChangedContent_UnderAPathThatDiffersInCase_ReplacesTheDocument()
    {
        var first = await PushAsync();

        var changed = await PushAsync(path: Path.ToUpperInvariant(), content: "New text.");

        changed.Should().Be(new PushDocumentResult(first.DocumentId, PushDocumentOutcomes.Updated, false, false));
        var document = _store.Documents.Should().ContainSingle().Subject;
        document.Content.Should().Be("New text.");
        document.Path.Should().Be(Path.ToUpperInvariant());
        _store.Chunks.Should().ContainSingle().Which.ChunkText.Should().Be("New text.");
        _audit.Of(SecurityAuditActions.DocumentPushed).Should().HaveCount(2);

        await ArchiveAsync(Path);
        document.ArchivedTime.Should().NotBeNull();
    }

    [Test]
    public async Task APush_LeavesTheOtherDocumentsOfTheSourceAlone()
    {
        await PushAsync(path: "a.md");
        await PushAsync(path: "b.md");

        _store.Documents.Select(x => x.Path).Should().Equal("a.md", "b.md");
        _store.Documents.Should().OnlyContain(x => x.ArchivedTime == null);
    }

    [Test]
    public async Task Archiving_ArchivesTheDocumentAndDropsItsChunks_AndAPushBringsItBack()
    {
        var pushed = await PushAsync();

        await ArchiveAsync();

        _store.Documents.Single().ArchivedTime.Should().NotBeNull();
        _store.Chunks.Should().BeEmpty();
        var auditEvent = _audit.Of(SecurityAuditActions.DocumentArchived).Should().ContainSingle().Subject;
        SecurityAuditTestKit.AssertNoPii(auditEvent, "sentinel");
        auditEvent.DetailsJson.Should().Contain($"\"documentId\":{pushed.DocumentId}");

        var again = () => ArchiveAsync();
        await again.Should().ThrowAsync<BeaconNotFoundException>();

        var back = await PushAsync();
        back.DocumentId.Should().Be(pushed.DocumentId);
        _store.Documents.Single().ArchivedTime.Should().BeNull();
        _store.Documents.Single().Content.Should().Be(Content);
        _store.Chunks.Should().NotBeEmpty();
    }

    [Test]
    public async Task Archiving_WipesTheTextInTheSameSave_AndTheOtherDocumentsKeepTheirs()
    {
        var pushed = await PushAsync();
        await PushAsync(path: "kept.md");
        _store.Documents.Single(x => x.Id == pushed.DocumentId).FrontmatterJson = """{"owner":"sentinel"}""";
        var chunkIds = _store.Chunks
            .Where(x => x.ImportedDocumentId == pushed.DocumentId)
            .Select(x => x.Id)
            .ToList();
        _store.Embeddings.AddRange(_store.Chunks.Select(x =>
            new McpEmbedding
            {
                ProjectId = ProjectId,
                OwnerType = McpEmbeddingOwnerType.DocChunk,
                OwnerId = x.Id,
                Model = "test",
                EmbeddingBytes = []
            }));
        var saves = _store.SaveCount;

        await ArchiveAsync();

        _store.SaveCount.Should().Be(saves + 1);
        var document = _store.Documents.Single(x => x.Id == pushed.DocumentId);
        document.ArchivedTime.Should().NotBeNull();
        document.Title.Should().Be(KnowledgeSourceRemoval.RemovedTitle);
        document.Content.Should().BeEmpty();
        document.ContentHash.Should().BeEmpty("a hash of a short text would still tell it");
        document.ContentBytes.Should().BeNull();
        document.FrontmatterJson.Should().BeNull();
        document.SourceUrl.Should().BeNull();
        chunkIds.Should().NotBeEmpty();
        _store.Chunks.Should().NotBeEmpty().And.NotContain(x => chunkIds.Contains(x.Id));
        _store.Embeddings.Should().NotBeEmpty().And.NotContain(x => chunkIds.Contains(x.OwnerId));
        var kept = _store.Documents.Single(x => x.Path == "kept.md");
        kept.Content.Should().Be(Content);
        kept.Title.Should().Be(Title);
    }

    [Test]
    public async Task PushingAndDeletingInALoop_DoesNotGrowTheStoredContent()
    {
        for (var i = 0; i < 25; i++)
        {
            await PushAsync(path: $"loop/{i}.md");
            await ArchiveAsync($"loop/{i}.md");
            await PushAsync(path: "loop/same.md");
            await ArchiveAsync("loop/same.md");
        }

        _store.Documents.Should().HaveCount(26).And.OnlyContain(x => x.ArchivedTime != null);
        _store.Documents.Sum(x => x.Content.Length).Should().Be(0);
        _store.Documents.Should().OnlyContain(x => x.SourceUrl == null && x.Title == KnowledgeSourceRemoval.RemovedTitle);
        _store.Chunks.Should().BeEmpty();
        _store.Embeddings.Should().BeEmpty();
    }

    [Test]
    public async Task TheSamePathInTwoSources_IsTwoDocuments_AndArchivingOneLeavesTheOther()
    {
        Source(13, ProjectId, "other", ListedKey);
        await PushAsync();
        await PushAsync(sourceKey: "other", content: "Other text.");

        await ArchiveAsync();

        _store.Documents.Should().HaveCount(2);
        _store.Documents.Single(x => x.KnowledgeSourceId == SourceId).ArchivedTime.Should().NotBeNull();
        var kept = _store.Documents.Single(x => x.KnowledgeSourceId == 13);
        kept.ArchivedTime.Should().BeNull();
        kept.Content.Should().Be("Other text.");
        _store.Chunks.Should().ContainSingle().Which.ImportedDocumentId.Should().Be(kept.Id);
    }

    [TestCase("  New title ", Link)]
    [TestCase(Title, " https://sentinel.example.com/new ")]
    [TestCase(Title, null)]
    public async Task AChangeOfTheTitleOrLinkAlone_IsAnUpdate_StoredTrimmed(string title, string? link)
    {
        await PushAsync();

        var changed = await PushAsync(title: title, link: link);

        changed.Outcome.Should().Be(PushDocumentOutcomes.Updated);
        _store.Documents.Single().Title.Should().Be(title.Trim());
        _store.Documents.Single().SourceUrl.Should().Be(link?.Trim());
    }

    [Test]
    public async Task AFailedReindex_IsReported_AndTheDocumentIsSaved()
    {
        _indexer
            .Setup(x => x.ReindexImportedDocumentsAsync(ProjectId, It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("refused"));

        var result = await PushAsync();

        result.ReindexFailed.Should().BeTrue();
        _store.Documents.Should().ContainSingle();
        _store.SaveCount.Should().Be(1);
    }

    // ---- access ----

    [Test]
    public async Task AKeyAnotherSourceOfTheProjectNames_IsRefused()
    {
        Source(13, ProjectId, "other", ListedKey + 1);
        _actor = ApiKey(ListedKey + 1, ProjectId);

        var push = () => PushAsync();
        var archive = () => ArchiveAsync();

        await push.Should().ThrowAsync<BeaconForbiddenException>().WithMessage(PushSourceAccess.NotAllowedMessage);
        await archive.Should().ThrowAsync<BeaconForbiddenException>().WithMessage(PushSourceAccess.NotAllowedMessage);
        AssertNothingWritten();
    }

    [TestCase("unlisted key")]
    [TestCase("empty project list")]
    [TestCase("no project list")]
    [TestCase("another project too")]
    [TestCase("another project")]
    [TestCase("admin session")]
    [TestCase("another kind")]
    [TestCase("nobody")]
    [TestCase("system")]
    public async Task AnyOtherCaller_IsRefused_AndNothingIsWritten(string caller)
    {
        _actor = caller switch
        {
            "unlisted key" => ApiKey(ListedKey + 1, ProjectId),
            "empty project list" => ApiKey(ListedKey),
            "no project list" => ApiKey(ListedKey) with { AllowedProjectIds = null },
            "another project too" => ApiKey(ListedKey, ProjectId, ProjectId + 1),
            "another project" => ApiKey(ListedKey, ProjectId + 1),
            "admin session" => RecordingSecurityAudit.User(3, "ext-ada", isAdmin: true),
            "another kind" => ApiKey(ListedKey, ProjectId) with { Kind = BeaconPrincipalKind.User },
            "nobody" => BeaconActor.Nobody,
            _ => BeaconActor.OffRequest
        };

        var push = () => PushAsync();
        var archive = () => ArchiveAsync();

        await push.Should().ThrowAsync<BeaconForbiddenException>().WithMessage(PushSourceAccess.NotAllowedMessage);
        await archive.Should().ThrowAsync<BeaconForbiddenException>().WithMessage(PushSourceAccess.NotAllowedMessage);
        AssertNothingWritten();
    }

    [Test]
    public async Task ACallerThatCouldNeverWrite_GetsTheSameAnswerForASourceThatDoesNotExist()
    {
        _actor = RecordingSecurityAudit.User(3, "ext-ada", isAdmin: true);

        var push = () => PushAsync(sourceKey: "missing");

        await push.Should().ThrowAsync<BeaconForbiddenException>().WithMessage(PushSourceAccess.NotAllowedMessage);
    }

    [Test]
    public async Task AnUnknownKey_ASourceOfAnotherProject_AndAConfluenceSource_AreNotFound()
    {
        Source(13, ProjectId + 1, "elsewhere", ListedKey);
        Source(14, ProjectId, "site", ListedKey).Type = KnowledgeSourceType.Confluence;

        foreach (var key in new[] { "missing", "elsewhere", "site" })
        {
            var push = () => PushAsync(sourceKey: key);

            await push.Should().ThrowAsync<BeaconNotFoundException>(key).WithMessage(PushSourceAccess.SourceNotFoundMessage);
        }

        AssertNothingWritten();
    }

    [Test]
    public async Task AKeyTakenOffTheSourceBetweenTheCheckAndTheWrite_IsRefusedInTheTransaction()
    {
        var writer = new StandInWriter((x, y, z) =>
        {
            _store.ListFor<ProjectKnowledgeSourceApiKey>().Clear();

            return Writer().WriteAsync(x, y, z);
        });

        var push = () => PushHandler(writer).HandleAsync(Command(), CancellationToken.None);

        await push.Should().ThrowAsync<BeaconForbiddenException>();
        AssertNothingWritten();
    }

    [Test]
    public async Task ASourceRemovedBetweenTheCheckAndTheWrite_IsNotFound()
    {
        var writer = new StandInWriter((x, y, z) => Task.FromResult(new ImportedDocumentWriteResult(0, 0, 0, 0, 0) { KnowledgeSourceGone = true }));

        var push = () => PushHandler(writer).HandleAsync(Command(), CancellationToken.None);
        var archive = () => ArchiveHandler(writer).HandleAsync(new ArchivePushedDocumentCommand(ProjectId, Key, Path), CancellationToken.None);

        await push.Should().ThrowAsync<BeaconNotFoundException>().WithMessage(PushSourceAccess.SourceNotFoundMessage);
        await archive.Should().ThrowAsync<BeaconNotFoundException>().WithMessage(PushSourceAccess.SourceNotFoundMessage);
    }

    [Test]
    public async Task ADisabledSource_AnswersAConflict_AndTheTurnedOffLock_RefusesWhoeverAsks()
    {
        _store.ListFor<ProjectKnowledgeSource>().Single().DisabledTime = DateTime.UtcNow;
        var push = () => PushAsync();
        var archive = () => ArchiveAsync();

        await push.Should().ThrowAsync<BeaconConflictException>().WithMessage(PushSourceAccess.DisabledMessage);
        await archive.Should().ThrowAsync<BeaconConflictException>().WithMessage(PushSourceAccess.DisabledMessage);

        // The Confluence lock does not turn the push API on.
        _options.Push.Enabled = false;
        _options.Enabled = true;
        await push.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.PushDisabledMessage);
        await archive.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.PushDisabledMessage);
        AssertNothingWritten();
    }

    // ---- limits ----

    [Test]
    public async Task ANewDocumentPastTheCount_IsRefused_WhileAReplacementIsNot()
    {
        _options.Push.MaxDocumentsPerSource = 1;
        await PushAsync(path: "a.md");

        var second = () => PushAsync(path: "b.md");
        await second.Should().ThrowAsync<BeaconValidationException>();

        var replaced = await PushAsync(path: "a.md", content: "Other text.");
        replaced.Outcome.Should().Be(PushDocumentOutcomes.Updated);
        _store.Documents.Should().ContainSingle();

        await ArchiveAsync("a.md");
        var after = await PushAsync(path: "b.md");
        after.Outcome.Should().Be(PushDocumentOutcomes.Added, "an archived document does not count");
    }

    [Test]
    public async Task GrowthPastTheSourcesBytes_IsRefused_AndShrinkingAnOverfullSourceIsNot()
    {
        await PushAsync(path: "a.md", content: new string('a', 60));
        _options.Push.MaxSourceBytes = 50;

        var larger = () => PushAsync(path: "a.md", content: new string('a', 61));
        await larger.Should().ThrowAsync<BeaconValidationException>();

        var smaller = await PushAsync(path: "a.md", content: new string('a', 55));
        smaller.Outcome.Should().Be(PushDocumentOutcomes.Updated);
    }

    [Test]
    public async Task TheSourcesBytes_AreCountedOverItsDocuments_UpToTheLimitItself_AndARestoredOneCounts()
    {
        _options.Push.MaxSourceBytes = 50;
        await PushAsync(path: "a.md", content: new string('a', 30));

        var past = () => PushAsync(path: "b.md", content: new string('b', 21));
        await past.Should().ThrowAsync<BeaconValidationException>();
        (await PushAsync(path: "b.md", content: new string('b', 20))).Outcome.Should().Be(PushDocumentOutcomes.Added);

        await ArchiveAsync("a.md");
        await PushAsync(path: "c.md", content: new string('c', 30));
        var restored = () => PushAsync(path: "a.md", content: new string('a', 30));
        await restored.Should().ThrowAsync<BeaconValidationException>();
    }

    [Test]
    public async Task TheDocumentLimit_CountsUtf8Bytes()
    {
        _options.Push.MaxDocumentBytes = 4;

        var tooLarge = () => PushAsync(content: "ččč");
        await tooLarge.Should().ThrowAsync<BeaconValidationException>().WithMessage("The content may be at most 4 bytes.");

        (await PushAsync(content: "čč")).Outcome.Should().Be(PushDocumentOutcomes.Added);
    }

    [Test]
    public async Task ADocumentThatMakesTooManyChunks_IsRefused_AndTheStoredOneKeepsItsChunks()
    {
        // Five sentences a chunk, one of them shared with the next: 9 sentences make 2 chunks, 10 make 3.
        _options.Push.MaxChunksPerDocument = 2;
        await PushAsync(content: string.Concat(Enumerable.Repeat("a. ", 9)));
        var stored = _store.Chunks.ToList();
        stored.Should().HaveCount(2);

        var push = () => PushAsync(content: string.Concat(Enumerable.Repeat("a. ", 10)));

        await push.Should().ThrowAsync<BeaconValidationException>().WithMessage("*more than the 2 search chunks*");
        _store.Chunks.Should().Equal(stored);
        _store.SaveCount.Should().Be(1);
        _audit.Events.Should().ContainSingle();
    }

    [Test]
    public async Task TheDefaultChunkLimit_RefusesALargeBodyOfVeryShortSentences_AndTakesALargeOrdinaryOne()
    {
        var shortSentences = () => PushAsync(content: string.Concat(Enumerable.Repeat("a. ", 170_000)));
        await shortSentences.Should().ThrowAsync<BeaconValidationException>();
        AssertNothingWritten();

        var ordinary = string.Concat(Enumerable.Repeat("A loan is in arrears once a payment is thirty days late, whatever the amount is. ", 6_000));
        (await PushAsync(content: ordinary)).Outcome.Should().Be(PushDocumentOutcomes.Added);
    }

    [Test]
    public async Task ADocumentOverTheChunkLimit_IsRefusedBeforeItsChunksAreBuilt()
    {
        // The largest body by default, one-character sentences: its 261,145 chunks together take about 3 GiB.
        _chunking = new McpSettingsData { DocChunkWindowSentences = 1000, DocChunkOverlapSentences = 999 };
        var content = string.Concat(Enumerable.Repeat(". ", 262_144));
        var push = () => PushAsync(content: content);

        var before = GC.GetTotalAllocatedBytes();
        await push.Should().ThrowAsync<BeaconValidationException>().WithMessage("*more than the 2000 search chunks*");

        (GC.GetTotalAllocatedBytes() - before).Should().BeLessThan(512L * 1024 * 1024);
        AssertNothingWritten();
    }

    [Test]
    public async Task ADocumentWithinTheChunkLimit_WhoseChunksAreTooLargeTogether_IsRefusedBeforeTheyAreBuilt()
    {
        // 3,999 sentences of 128 characters make exactly the 2,000 chunks allowed at 2000/1999: 984 MiB of text.
        var content = string.Concat(Enumerable.Repeat(new string('a', 127) + ". ", 3_999));
        _chunking = new McpSettingsData { DocChunkWindowSentences = 2000, DocChunkOverlapSentences = 1999 };
        var push = () => PushAsync(content: content);

        var before = GC.GetTotalAllocatedBytes();
        await push.Should().ThrowAsync<BeaconValidationException>().WithMessage("*more than the 8388608 characters*");

        (GC.GetTotalAllocatedBytes() - before).Should().BeLessThan(256L * 1024 * 1024);
        AssertNothingWritten();

        // The same document at the default chunk settings.
        _chunking = new McpSettingsData();
        (await PushAsync(content: content)).Outcome.Should().Be(PushDocumentOutcomes.Added);
        _store.Chunks.Should().HaveCount(1_000);
    }

    // ---- input ----

    [TestCase("")]
    [TestCase("/a.md")]
    [TestCase("a.md/")]
    [TestCase("a//b.md")]
    [TestCase("a/../b.md")]
    [TestCase("./a.md")]
    [TestCase("a/ b.md")]
    [TestCase("a /b.md")]
    [TestCase("a\\b.md")]
    [TestCase("a\nb.md")]
    [TestCase("%2Fa.md")]
    [TestCase("a.md%2F")]
    [TestCase("a%2F%2Fb.md")]
    [TestCase("a/%2Fb.md")]
    [TestCase("a%2F..%2Fb.md")]
    [TestCase("..%2fb.md")]
    [TestCase("a%2F.%2Fb.md")]
    [TestCase("a%2F b.md")]
    public async Task ABadPath_IsRefused_WithoutRepeatingIt(string path)
    {
        var push = () => PushAsync(path: path);
        var archive = () => ArchiveAsync(path);

        await push.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.PathMessage);
        await archive.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.PathMessage);
        AssertNothingWritten();
    }

    // A client generated from the OpenAPI document sends the path as one parameter, its slashes encoded.
    [TestCase("loans%2Farrears.md")]
    [TestCase("loans%2farrears.md")]
    public async Task AnEncodedSlash_IsReadAsASlash_OnPushAndOnDelete(string encoded)
    {
        var pushed = await PushAsync(path: encoded);

        _store.Documents.Should().ContainSingle().Which.Path.Should().Be("loans/arrears.md");
        (await PushAsync(path: "loans/arrears.md")).Should().Be(pushed with { Outcome = PushDocumentOutcomes.Unchanged });

        await ArchiveAsync(encoded);

        _store.Documents.Should().ContainSingle().Which.ArchivedTime.Should().NotBeNull();
    }

    [Test]
    public void AnEncodedSlash_CountsAsOneCharacter_AndNeverStaysInAPath()
    {
        var segment = new string('p', (ProjectImportedDocument.MaxPathLength - 1) / 2);
        var longest = $"{segment}%2F{segment}p";

        PushSourceInput.Path(longest).Should().HaveLength(ProjectImportedDocument.MaxPathLength).And.NotContain("%");
        PushSourceInput.Path("a%2Fb%2fc.md").Should().Be("a/b/c.md");
        PushSourceInput.Path("100%25.md").Should().Be("100%25.md", "only an encoded slash is read; the route has decoded the rest");

        var fileName = () => UploadSource.FileName("a%2Fb.md");
        fileName.Should().Throw<BeaconValidationException>().WithMessage(UploadSource.FolderMessage, "an uploaded file's name still takes no folder");
    }

    [Test]
    public void APathAtTheColumnsLength_IsAccepted_AndOneLongerIsNot()
    {
        PushSourceInput.Path(new string('p', ProjectImportedDocument.MaxPathLength)).Should().HaveLength(ProjectImportedDocument.MaxPathLength);

        var tooLong = () => PushSourceInput.Path(new string('p', ProjectImportedDocument.MaxPathLength + 1));
        tooLong.Should().Throw<BeaconValidationException>();
    }

    [Test]
    public void TextWithALoneSurrogate_IsRefusedEverywhere_AndAPairIsNot()
    {
        var lone = "a" + (char)0xD800;
        var path = () => PushSourceInput.Path(lone);
        var title = () => PushSourceInput.Title(lone);
        var content = () => PushSourceInput.Content(lone + "b", _options.Push);

        path.Should().Throw<BeaconValidationException>();
        title.Should().Throw<BeaconValidationException>();
        content.Should().Throw<BeaconValidationException>();
        PushSourceInput.Content("a 😀", _options.Push).Should().Be("a 😀");
    }

    [TestCase(null)]
    [TestCase("  ")]
    [TestCase("two\nlines")]
    public async Task ABadTitle_IsRefused(string? title)
    {
        var push = () => PushAsync(title: title!);

        await push.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.TitleMessage);
    }

    [TestCase(null)]
    [TestCase(" \n")]
    [TestCase("a\0b")]
    public async Task BadContent_IsRefused(string? content)
    {
        var push = () => PushAsync(content: content!);

        await push.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.ContentMessage);
    }

    [TestCase("http://example.com/a")]
    [TestCase("javascript:alert(1)")]
    [TestCase("/relative")]
    public async Task ALinkAReaderWouldNotBeShown_IsRefused(string link)
    {
        var push = () => PushAsync(link: link);

        await push.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.LinkMessage);
    }

    [Test]
    public async Task ALostRaceForThePath_IsAConflict()
    {
        _store.FailNextSave = new DbUpdateException("duplicate key", new Npgsql.PostgresException("duplicate key", "ERROR", "ERROR", "23505"));

        var push = () => PushAsync();

        await push.Should().ThrowAsync<BeaconConflictException>().WithMessage(PushDocumentHandler.PathTakenMessage);
    }

    private static BeaconActor ApiKey(int id, params int[] projectIds)
    {
        return new BeaconActor("ext-owner", false)
        {
            Kind = BeaconPrincipalKind.ApiKey,
            IsApiKey = true,
            BeaconUserId = 3,
            IsActiveUser = true,
            ApiKeyId = id,
            AllowedProjectIds = projectIds
        };
    }

    private ProjectKnowledgeSource Source(int id, int projectId, string key, int apiKeyId)
    {
        var source = new ProjectKnowledgeSource
        {
            Id = id,
            ProjectId = projectId,
            Type = KnowledgeSourceType.Push,
            Name = $"Source {id}",
            PushKey = key
        };
        _store.ListFor<ProjectKnowledgeSource>().Add(source);
        _store.ListFor<ProjectKnowledgeSourceApiKey>().Add(new ProjectKnowledgeSourceApiKey { KnowledgeSourceId = id, ApiKeyId = apiKeyId });

        return source;
    }

    private static PushDocumentCommand Command(
        string sourceKey = Key,
        string path = Path,
        string title = Title,
        string content = Content,
        string? link = Link)
    {
        return new PushDocumentCommand(ProjectId, sourceKey, path, title, content, link);
    }

    private Task<PushDocumentResult> PushAsync(
        string sourceKey = Key,
        string path = Path,
        string title = Title,
        string content = Content,
        string? link = Link)
    {
        return PushHandler(Writer()).HandleAsync(Command(sourceKey, path, title, content, link), CancellationToken.None);
    }

    private Task ArchiveAsync(string path = Path)
    {
        return ArchiveHandler(Writer()).HandleAsync(new ArchivePushedDocumentCommand(ProjectId, Key, path), CancellationToken.None);
    }

    private PushDocumentHandler PushHandler(IKnowledgeDocumentWriter writer)
    {
        return new PushDocumentHandler(
            _store.Factory().Object,
            writer,
            RecordingSecurityAudit.Accessor(_actor),
            Options.Create(_options),
            _audit,
            NullLogger<PushDocumentHandler>.Instance,
            _indexer.Object);
    }

    private ArchivePushedDocumentHandler ArchiveHandler(IKnowledgeDocumentWriter writer)
    {
        return new ArchivePushedDocumentHandler(
            _store.Factory().Object,
            writer,
            RecordingSecurityAudit.Accessor(_actor),
            Options.Create(_options),
            _audit,
            NullLogger<ArchivePushedDocumentHandler>.Instance);
    }

    private ImportedDocumentWriter Writer()
    {
        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetEffectiveSettingsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_chunking);

        return new ImportedDocumentWriter(_store.Factory().Object, settings.Object, _audit, NullLogger<ImportedDocumentWriter>.Instance, _indexer.Object);
    }

    private void AssertNothingWritten()
    {
        _store.SaveCount.Should().Be(0);
        _store.Documents.Should().BeEmpty();
        _audit.Events.Should().BeEmpty();
    }

    private sealed class StandInWriter(Func<int, IReadOnlyList<ImportedDocumentSet>, CancellationToken, Task<ImportedDocumentWriteResult>> write) : IKnowledgeDocumentWriter
    {
        public Task<ImportedDocumentWriteResult> WriteAsync(int projectId, IReadOnlyList<ImportedDocumentSet> sets, CancellationToken cancellationToken)
        {
            return write(projectId, sets, cancellationToken);
        }

        public Task<ImportedDocumentWriteResult> WriteAsync(
            int projectId,
            Func<BeaconContext, CancellationToken, Task<IReadOnlyList<ImportedDocumentSet>>> setsInTransaction,
            CancellationToken cancellationToken)
        {
            throw new NotSupportedException("A pushed document's sets are known before the write.");
        }
    }
}
