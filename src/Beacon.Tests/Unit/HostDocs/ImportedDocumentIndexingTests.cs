using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.Projects;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Core.Worker;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.HostDocs;

/// <summary>
/// The embedding of written documents is handed to one waiting job per project, no document is left without one, and a
/// document's state follows its chunks and vectors.
/// </summary>
[TestFixture]
public class ImportedDocumentIndexingTests
{
    private const int ProjectId = 7;

    private DocsStore _store = null!;
    private Project _project = null!;
    private Mock<IDocChunkIndexingService> _indexing = null!;
    private Mock<IBeaconScheduler> _scheduler = null!;
    private ListLogger<ImportedDocumentWriter> _logger = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new DocsStore();
        _project = new Project { Id = ProjectId, Name = "Docs" };
        _store.Projects.Add(_project);
        _logger = new ListLogger<ImportedDocumentWriter>();

        _indexing = new Mock<IDocChunkIndexingService>();
        _indexing.Setup(x => x.IndexesProjectAsync(ProjectId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _indexing.Setup(x => x.StoredModelFingerprint).Returns(string.Empty);
        _indexing.Setup(x => x.IndexPendingImportedDocumentsAsync(ProjectId, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        _scheduler = new Mock<IBeaconScheduler>();
        _scheduler.Setup(x => x.IndexesDocumentsInBackground).Returns(true);
        _scheduler.Setup(x => x.EnqueueDocumentIndexing(ProjectId)).ReturnsAsync("job-1");
    }

    [Test]
    public async Task WritesWhileAJobWaits_AreStored_AndHandOverOneJobTogether()
    {
        var first = await WriteAsync("a.md", "Loans are paid monthly.");
        var second = await WriteAsync("b.md", "Claims live elsewhere.");

        first.IndexingPending.Should().BeTrue();
        second.IndexingPending.Should().BeTrue();
        first.ReindexFailed.Should().BeFalse();
        _store.Documents.Select(x => x.Path).Should().Equal("a.md", "b.md");
        _scheduler.Verify(x => x.EnqueueDocumentIndexing(ProjectId), Times.Once);
        VerifyIndexedInRequest(Times.Never());
    }

    [Test]
    public async Task AWriteWhileTheJobRuns_HandsOverTheNext_BecauseTheRunMayHavePassedItsDocuments()
    {
        await WriteAsync("a.md", "Loans are paid monthly.");
        _indexing
            .Setup(x => x.IndexPendingImportedDocumentsAsync(ProjectId, It.IsAny<CancellationToken>()))
            .Returns(() => WriteAsync("b.md", "Claims live elsewhere."));

        await new ImportedDocumentIndexer(_store.Factory().Object, _indexing.Object).RunAsync(ProjectId, CancellationToken.None);

        _scheduler.Verify(x => x.EnqueueDocumentIndexing(ProjectId), Times.Exactly(2));
        _project.DocumentIndexingQueuedTime.Should().NotBeNull("the second job waits");
    }

    [TestCase(-9, 0)]
    [TestCase(-11, 1)]
    public async Task AJobThatNeverStarted_IsReplacedOnceItCountsAsLost(int queuedMinutes, int enqueued)
    {
        _project.DocumentIndexingQueuedTime = DateTime.UtcNow.AddMinutes(queuedMinutes);

        var result = await WriteAsync("a.md", "Loans are paid monthly.");

        result.IndexingPending.Should().BeTrue();
        _scheduler.Verify(x => x.EnqueueDocumentIndexing(ProjectId), Times.Exactly(enqueued));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AJobThatCannotBeHandedOver_IndexesEverythingPendingInTheRequest_AndLeavesNoMark(bool throws)
    {
        var enqueue = _scheduler.Setup(x => x.EnqueueDocumentIndexing(ProjectId));
        if (throws)
        {
            enqueue.ThrowsAsync(new InvalidOperationException("queue at host-a refused"));
        }
        else
        {
            enqueue.ReturnsAsync((string?)null);
        }

        var result = await WriteAsync("a.md", "Loans are paid monthly.");

        result.Should().BeEquivalentTo(new { Added = 1, ReindexFailed = false, IndexingPending = false });
        _project.DocumentIndexingQueuedTime.Should().BeNull();
        _indexing.Verify(x => x.IndexPendingImportedDocumentsAsync(ProjectId, It.IsAny<CancellationToken>()), Times.Once);
        _logger.Entries.Should().ContainSingle(x => x.Level == LogLevel.Warning)
            .Which.Message.Should().NotContain("host-a");
    }

    [Test]
    public async Task ACallerThatLeavesAfterTheSave_StillGetsItsJob()
    {
        using var cancellation = new CancellationTokenSource();
        _indexing
            .Setup(x => x.IndexesProjectAsync(ProjectId, It.IsAny<CancellationToken>()))
            .Callback(cancellation.Cancel)
            .ReturnsAsync(true);

        var result = await WriteAsync("a.md", "Loans are paid monthly.", cancellation.Token);

        result.IndexingPending.Should().BeTrue();
        _scheduler.Verify(x => x.EnqueueDocumentIndexing(ProjectId), Times.Once);
    }

    [Test]
    public async Task AProjectWhoseDocumentsAreNotEmbedded_GetsNoJob_AndIsNotPending()
    {
        _indexing.Setup(x => x.IndexesProjectAsync(ProjectId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await WriteAsync("a.md", "Loans are paid monthly.");

        result.IndexingPending.Should().BeFalse();
        _scheduler.Verify(x => x.EnqueueDocumentIndexing(It.IsAny<int>()), Times.Never);
    }

    [Test]
    public async Task AnUnchangedWrite_HandsOverNothing()
    {
        await WriteAsync("a.md", "Loans are paid monthly.");
        _project.DocumentIndexingQueuedTime = null;

        await WriteAsync("a.md", "Loans are paid monthly.");

        _scheduler.Verify(x => x.EnqueueDocumentIndexing(ProjectId), Times.Once);
    }

    [Test]
    public async Task AHostWithoutTheJob_IndexesTheWrittenDocumentsInTheRequest()
    {
        _scheduler.Setup(x => x.IndexesDocumentsInBackground).Returns(false);

        var result = await WriteAsync("a.md", "Loans are paid monthly.");

        result.IndexingPending.Should().BeFalse();
        _scheduler.Verify(x => x.EnqueueDocumentIndexing(It.IsAny<int>()), Times.Never);
        VerifyIndexedInRequest(Times.Once());
        _project.DocumentIndexingQueuedTime.Should().BeNull();
    }

    [Test]
    public async Task IndexingThatFailsInTheRequest_IsFailedAndPending()
    {
        _scheduler.Setup(x => x.IndexesDocumentsInBackground).Returns(false);
        _indexing
            .Setup(x => x.ReindexImportedDocumentsAsync(ProjectId, It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("down"));

        var result = await WriteAsync("a.md", "Loans are paid monthly.");

        result.Should().BeEquivalentTo(new { ReindexFailed = true, IndexingPending = true });
        result.Equals(result with { IndexingPending = false }).Should().BeFalse();
    }

    [Test]
    public async Task ADocumentIsPending_UntilEveryChunkHasACurrentVector_AndAgainOnceItIsRewritten()
    {
        await WriteAsync("a.md", "Loans are paid monthly.");
        (await StateAsync()).Should().Be(DocumentIndexingState.Pending);

        var vector = AddVector(_store.Chunks.Single().Id);
        (await StateAsync()).Should().Be(DocumentIndexingState.Indexed);

        vector.EmbeddingVersion = CurrentEmbedding.Version - 1;
        (await StateAsync()).Should().Be(DocumentIndexingState.Pending, "a vector of another version is made again");

        vector.EmbeddingVersion = CurrentEmbedding.Version;
        _indexing.Setup(x => x.StoredModelFingerprint).Returns("model-b");
        (await StateAsync()).Should().Be(DocumentIndexingState.Pending, "the model changed");
        vector.ModelFingerprint = "model-b";
        (await StateAsync()).Should().Be(DocumentIndexingState.Indexed);

        await WriteAsync("a.md", "Loans are paid weekly.");
        _store.Embeddings.Should().BeEmpty("the vector of the replaced text goes with it, before anything new is embedded");
        (await StateAsync()).Should().Be(DocumentIndexingState.Pending);
    }

    [Test]
    public async Task ADocumentIsKeywordOnly_WhereNothingIsEmbedded()
    {
        await WriteAsync("a.md", "Loans are paid monthly.");
        _indexing.Setup(x => x.IndexesProjectAsync(ProjectId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        (await StateAsync()).Should().Be(DocumentIndexingState.KeywordOnly);
        (await StateAsync(withIndexer: false)).Should().Be(DocumentIndexingState.KeywordOnly);
    }

    [Test]
    public async Task TheList_CarriesEachDocumentsOwnState()
    {
        await WriteAsync("a.md", "Loans are paid monthly.");
        AddVector(_store.Chunks.Single().Id);
        await WriteAsync("b.md", "Claims live elsewhere.");

        var result = await new GetImportedDocumentsHandler(_store.Factory().Object, TestAudiences.Project, _indexing.Object)
            .HandleAsync(new GetImportedDocumentsQuery(ProjectId), CancellationToken.None);

        result.Documents.Select(x => (x.Path, x.Indexing)).Should().Equal(
            ("a.md", DocumentIndexingState.Indexed),
            ("b.md", DocumentIndexingState.Pending));
    }

    private async Task<DocumentIndexingState?> StateAsync(bool withIndexer = true)
    {
        var result = await new GetImportedDocumentHandler(_store.Factory().Object, TestAudiences.Project, withIndexer ? _indexing.Object : null)
            .HandleAsync(new GetImportedDocumentQuery(ProjectId, _store.Documents.Single().Id), CancellationToken.None);

        return result.Document!.Indexing;
    }

    private McpEmbedding AddVector(int chunkId)
    {
        var vector = new McpEmbedding
        {
            Id = _store.NextId(),
            ProjectId = ProjectId,
            OwnerType = McpEmbeddingOwnerType.DocChunk,
            OwnerId = chunkId,
            EmbeddingBytes = [1],
            Model = CurrentEmbedding.Model,
            EmbeddingVersion = CurrentEmbedding.Version
        };
        _store.Embeddings.Add(vector);

        return vector;
    }

    private void VerifyIndexedInRequest(Times times)
    {
        _indexing.Verify(x => x.ReindexImportedDocumentsAsync(ProjectId, It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()), times);
    }

    private Task<ImportedDocumentWriteResult> WriteAsync(string path, string content, CancellationToken cancellationToken = default)
    {
        var settings = SettingsProviderMock.Create(new McpSettingsData { DocChunkWindowSentences = 5, DocChunkOverlapSentences = 1 });
        var writer = new ImportedDocumentWriter(_store.Factory().Object, settings.Object, new RecordingSecurityAudit(), _logger, _indexing.Object, _scheduler.Object);

        return writer.WriteAsync(
            ProjectId,
            [new ImportedDocumentSet("inventory", [new ImportedDocumentInput(path, path, content, null)], ImportedDocumentRemoval.PartialSet)],
            cancellationToken);
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
