using FluentAssertions;
using Beacon.Core.Services.Metadata;
using Beacon.Core.Models.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Beacon.AI.Services.Embeddings;
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// Tier-3 ⑨ regression guard for <see cref="KnowledgeGraphService.GetRelevantDocChunksAsync"/>: the query
/// must be embedded the SAME way doc chunks are indexed (RAW, not masked). Masking is a SQL-exemplar
/// technique that strips literals/numbers — using it on prose RAG puts the query vector in a different
/// representation region than the raw chunk vectors and silently degrades recall (Stage-1 finding, 2026-07-13).
/// This test seeds one chunk whose stored vector is Embed(raw question) and a decoy whose vector is
/// Embed(Mask(question)); the raw-match chunk must win. It PASSES with raw-question embedding and FAILS with
/// the masked-question bug. Runs the in-memory cosine path (non-Npgsql provider) with the deterministic
/// FakeEmbeddingService — no DB, no forbidden UseInMemoryDatabase (§4.7).
/// </summary>
[TestFixture]
public class DocChunkRetrievalTests
{
    private const int ProjectId = 3;
    private const string Question = "How many orders were placed in 2023?";
    private const string RawMatchText = "RAW_MATCH chunk";
    private const string MaskedMatchText = "MASKED_MATCH chunk";

    [Test]
    public async Task GetRelevantDocChunks_EmbedsRawQuestion_MatchingRawIndexedChunks_NotMasked()
    {
        var embedder = new FakeEmbeddingService();

        // Chunk 1's stored vector == Embed(RAW question); chunk 2's == Embed(Mask(question)). Only the
        // query-embedding representation decides which is the exact (cosine 1.0) match.
        var rawQuestionVector = await embedder.EmbedAsync(Question, CancellationToken.None);
        var maskedQuestionVector = await embedder.EmbedAsync(EmbeddingMaskingHelper.Mask(Question), CancellationToken.None);

        var chunks = new List<McpDocChunk>
        {
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = RawMatchText, SortOrder = 0 },
            new() { Id = 2, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = MaskedMatchText, SortOrder = 1 }
        };
        var embeddings = new List<McpEmbedding>
        {
            NewDocChunkEmbedding(ownerId: 1, rawQuestionVector),
            NewDocChunkEmbedding(ownerId: 2, maskedQuestionVector)
        };

        var service = BuildService(embedder, chunks, embeddings);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, topK: 1, CancellationToken.None);

        hits.Should().ContainSingle();
        hits[0].ChunkText.Should().Be(RawMatchText,
            "the query must be embedded RAW to match raw-indexed chunks — masking it would rank the MASKED_MATCH decoy first");
        hits[0].SectionType.Should().Be(ProjectDocSectionType.DataModel, "a hit carries its section's type, which says whether it can list discovered values");
    }

    [Test]
    public async Task GetRelevantDocChunks_ReturnsEachHitsSourceScoreAndMatch_InSimilarityOrder()
    {
        var embedder = new FakeEmbeddingService();
        var question = await embedder.EmbedAsync(Question, CancellationToken.None);
        var opposite = question
            .Select(x => -x)
            .ToArray();
        var half = question
            .Select((x, i) => i < question.Length / 2 ? x : 0)
            .ToArray();
        var page = Document(7, "Order runbook", "123456", "confluence:3", "https://example.atlassian.net/wiki/123456");
        var unsafePage = Document(8, "Notes", "notes.md", "docs:dir:docs", "http://example.test/notes");
        var chunks = new List<McpDocChunk>
        {
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = "Orders are immutable." },
            new() { Id = 2, ProjectId = ProjectId, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Refunds take two days." },
            new() { Id = 3, ProjectId = ProjectId, ImportedDocumentId = 8, ImportedDocument = unsafePage, ChunkText = "Unrelated." },
            new() { Id = 4, ProjectId = ProjectId, SourceSectionId = 11, ChunkText = "Unrelated too." }
        };
        var embeddings = new List<McpEmbedding>
        {
            NewDocChunkEmbedding(3, opposite),
            NewDocChunkEmbedding(2, half),
            NewDocChunkEmbedding(1, question),
            NewDocChunkEmbedding(4, opposite)
        };
        var service = BuildService(embedder, chunks, embeddings);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, topK: 5, CancellationToken.None);

        hits.Select(x => x.ChunkId).Should().Equal(1, 2, 3, 4);

        hits[0].SectionTitle.Should().Be("Data Model");
        hits[0].FromSection.Should().BeTrue();
        hits[0].DocumentTitle.Should().BeNull();
        hits[0].DocumentPath.Should().BeNull();
        hits[0].SourceKey.Should().BeNull();
        hits[0].Score.Should().BeApproximately(1, 1e-6);
        hits[0].MatchedBy.Should().Be(DocChunkMatch.Both);

        hits[1].DocumentTitle.Should().Be("Order runbook");
        hits[1].DocumentPath.Should().Be("123456");
        hits[1].SourceKey.Should().Be("confluence:3");
        hits[1].SourceLink.Should().Be("https://example.atlassian.net/wiki/123456");
        hits[1].SectionTitle.Should().BeNull();
        hits[1].FromSection.Should().BeFalse();
        hits[1].Score.Should().BeApproximately(EmbeddingCodec.Cosine(question, half), 1e-9);
        hits[1].MatchedBy.Should().Be(DocChunkMatch.Vector, "no search term (many, orders, placed, 2023) occurs in it");

        hits[2].SourceLink.Should().BeNull("only an https link is handed out");
        hits[2].Score.Should().BeApproximately(-1, 1e-6, "a weak match can be told from a strong one");

        hits[3].SectionTitle.Should().BeNull("a section is read only inside the caller's project");
        hits[3].FromSection.Should().BeTrue();
        hits[3].MayListValues.Should().BeTrue("the type of a section outside the project cannot be told");
        hits[1].MayListValues.Should().BeFalse("an imported document's chunk names no section");
    }

    // A caller below Project gets the documents its audience is served, each with its source and score, and nothing of the
    // generated documentation: a row that names a section and a document, which no writer makes, is served to nobody.
    [TestCase(DocumentAudience.SignedIn, new[] { 2, 3, 4 })]
    [TestCase(DocumentAudience.Public, new[] { 2, 4 })]
    public async Task GetRelevantDocChunks_ForANarrowAudience_CarriesTheDocumentsSourceAndScore_AndNoSection(DocumentAudience audience, int[] expected)
    {
        var embedder = new FakeEmbeddingService();
        var question = await embedder.EmbedAsync(Question, CancellationToken.None);
        var half = question
            .Select((x, i) => i < question.Length / 2 ? x : 0)
            .ToArray();
        var opposite = question
            .Select(x => -x)
            .ToArray();
        var page = Document(7, "Orders runbook", "runbook.md", "docs:dir:docs", "https://example.test/runbook", DocumentAudience.Public);
        var memberPage = Document(8, "Members", "members.md", "docs:dir:members", "http://example.test/members", DocumentAudience.SignedIn);
        var projectPage = Document(9, "Internal", "internal.md", "docs:dir:internal", "https://example.test/internal");
        var chunks = new List<McpDocChunk>
        {
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = "Orders are immutable." },
            new() { Id = 2, ProjectId = ProjectId, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Refunds take two days." },
            new() { Id = 3, ProjectId = ProjectId, ImportedDocumentId = 8, ImportedDocument = memberPage, ChunkText = "Members only." },
            new() { Id = 4, ProjectId = ProjectId, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Unrelated." },
            new() { Id = 5, ProjectId = ProjectId, ImportedDocumentId = 9, ImportedDocument = projectPage, ChunkText = "Orders, internal." },
            new() { Id = 6, ProjectId = ProjectId, SourceSectionId = 10, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Orders, of both." }
        };
        var embeddings = new List<McpEmbedding>
        {
            NewDocChunkEmbedding(4, opposite),
            NewDocChunkEmbedding(3, half),
            NewDocChunkEmbedding(2, question),
            NewDocChunkEmbedding(1, question),
            NewDocChunkEmbedding(5, question),
            NewDocChunkEmbedding(6, question)
        };
        var service = BuildService(embedder, chunks, embeddings);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Of(audience), topK: 5, CancellationToken.None);

        hits.Select(x => x.ChunkId).Should().Equal(expected);
        hits.Should().OnlyContain(x => x.SectionTitle == null && x.SectionType == null && !x.FromSection);

        hits[0].DocumentTitle.Should().Be("Orders runbook");
        hits[0].DocumentPath.Should().Be("runbook.md");
        hits[0].SourceKey.Should().Be("docs:dir:docs");
        hits[0].SourceLink.Should().Be("https://example.test/runbook");
        hits[0].Score.Should().BeApproximately(1, 1e-6);
        hits[0].MatchedBy.Should().Be(DocChunkMatch.Both, "the document's title holds a search term");
        hits[^1].Score.Should().BeApproximately(-1, 1e-6);
        if (audience == DocumentAudience.SignedIn)
        {
            hits[1].DocumentTitle.Should().Be("Members");
            hits[1].SourceLink.Should().BeNull("only an https link is handed out");
            hits[1].Score.Should().BeApproximately(EmbeddingCodec.Cosine(question, half), 1e-9);
            hits[1].MatchedBy.Should().Be(DocChunkMatch.Vector);
        }
    }

    [Test]
    public async Task GetRelevantDocChunks_AZeroStoredVectorHasNoScore_AnOrthogonalOneScoresZero([Values] DocumentAudience audience)
    {
        var service = BuildService(new FixedEmbeddingService(Axis(0)), TwoChunks(audience), [NewDocChunkEmbedding(1, Axis(1)), NewDocChunkEmbedding(2, new float[384])]);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Of(audience), topK: 5, CancellationToken.None);

        hits.Select(x => (x.ChunkId, x.Score)).Should().Equal((1, 0d), (2, null));
    }

    [Test]
    public async Task GetRelevantDocChunks_AZeroQueryVector_GivesNoHitAScore([Values] DocumentAudience audience)
    {
        var service = BuildService(new FixedEmbeddingService(new float[384]), TwoChunks(audience), [NewDocChunkEmbedding(1, Axis(1)), NewDocChunkEmbedding(2, Axis(2))]);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Of(audience), topK: 5, CancellationToken.None);

        hits.Should().HaveCount(2).And.OnlyContain(x => x.Score == null);
    }

    // Under the row-data lock the chunks that may list values must not use up the limit: the eight nearest chunks are cut
    // from a data model section, and below them lie two chunks that list no values among others that may. The plain
    // retrieval is unchanged; the lock's one returns the nearest chunks DocChunkHit.MayListValues lets through.
    [TestCase(1, new[] { 20 })]
    [TestCase(2, new[] { 20, 21 })]
    [TestCase(3, new[] { 20, 21, 26 })]
    [TestCase(6, new[] { 20, 21, 26 })]
    public async Task WithoutListedValues_ConsidersTheSafeChunksBelowTheFirstTopK(int topK, int[] expected)
    {
        var (service, _) = RankedWorld(valueListingFirst: 8);

        var plain = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, topK, CancellationToken.None);
        var safe = await service.GetRelevantDocChunksWithoutListedValuesAsync(ProjectId, Question, DocumentAudienceScope.Project, topK, CancellationToken.None);

        plain.Select(x => x.ChunkId).Should().Equal(Enumerable.Range(101, topK), "without the lock the nearest chunks are returned as before");
        safe.Select(x => x.ChunkId).Should().Equal(expected, "the nearest chunks that list no values, in similarity order");
        safe.Should().OnlyContain(x => !x.MayListValues);
        safe.Select(x => x.Score).Should().BeInDescendingOrder();
    }

    // What the lock's retrieval never returns, however much room is left: a chunk of a section another project owns, of a
    // section of a type this version does not know, of no known origin, and one naming a section and a document.
    [Test]
    public async Task WithoutListedValues_NeverReturnsAChunkThatMayListValues()
    {
        var (service, _) = RankedWorld(valueListingFirst: 0);

        var plain = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, topK: 50, CancellationToken.None);
        var safe = await service.GetRelevantDocChunksWithoutListedValuesAsync(ProjectId, Question, DocumentAudienceScope.Project, topK: 50, CancellationToken.None);

        plain.Select(x => x.ChunkId).Should().Equal([20, 21, 22, 23, 24, 26], "a chunk naming a section and a document is served to nobody");
        plain.Where(x => x.MayListValues).Select(x => x.ChunkId).Should().Equal(22, 23, 24);
        safe.Select(x => x.ChunkId).Should().Equal(20, 21, 26);
        safe.Should().BeEquivalentTo(plain.Where(x => !x.MayListValues), x => x.WithStrictOrdering(), "the one rule decides, on the same hits");
    }

    // The cost is bounded: the candidates are sixteen times the limit (256 at most), read in at most three slices. A safe
    // chunk within them is found; one below them is not, and the lock's retrieval then returns nothing.
    [TestCase(1, 15, new[] { 20 }, 3)]
    [TestCase(1, 16, new int[0], 3)]
    [TestCase(1, 4, new[] { 20 }, 3)]
    [TestCase(1, 3, new[] { 20 }, 2)]
    [TestCase(1, 0, new[] { 20 }, 1)]
    [TestCase(20, 255, new[] { 20 }, 3)]
    [TestCase(20, 256, new int[0], 3)]
    public async Task WithoutListedValues_ReadsABoundedNumberOfCandidates_InAtMostThreeSlices(int topK, int valueListingFirst, int[] expected, int slices)
    {
        var (service, chunkQueries) = RankedWorld(valueListingFirst, safeBelow: 1);

        await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, topK, CancellationToken.None);
        var plainQueries = chunkQueries();
        var safe = await service.GetRelevantDocChunksWithoutListedValuesAsync(ProjectId, Question, DocumentAudienceScope.Project, topK, CancellationToken.None);

        safe.Select(x => x.ChunkId).Should().Equal(expected);
        plainQueries.Should().Be(2, "the vector scan's served chunks, then the one read of the hit chunks");
        (chunkQueries() - plainQueries).Should().Be(1 + slices, "one vector scan, then one read of the chunks per slice");
    }

    [TestCase(1, 16)]
    [TestCase(3, 48)]
    [TestCase(6, 96)]
    [TestCase(16, 256)]
    [TestCase(17, 256)]
    [TestCase(256, 256)]
    [TestCase(300, 300)]
    [TestCase(int.MaxValue, int.MaxValue)]
    public void WithoutListedValues_CandidatesAreSixteenTimesTheLimit_AtMost256_AndNeverFewerThanTheLimit(int limit, int expected)
    {
        KnowledgeGraphService.WithoutListedValuesCandidates(limit).Should().Be(expected);
    }

    // DocChunkTopK is saved and read as at most 50: the widened read then stops at its own 256 candidates, so the setting
    // can no longer make the candidate count grow with it (the branch that returns the limit itself).
    [Test]
    public void WithoutListedValues_AtTheLargestDocChunkTopK_TheCandidatesAreTheCap()
    {
        var largest = Beacon.Core.Configuration.McpSettingsRanges.DocChunkTopKMaximum;

        largest.Should().BeLessThan(KnowledgeGraphService.WithoutListedValuesMaxCandidates);
        KnowledgeGraphService.WithoutListedValuesCandidates(largest).Should().Be(KnowledgeGraphService.WithoutListedValuesMaxCandidates);
    }

    // A service that implements only the plain retrieval (a host's own, or a decorator that forwards nothing else) gets the
    // interface's default: the nearest topK with the chunks that may list values left out of them.
    [Test]
    public async Task WithoutListedValues_TheInterfaceDefault_LeavesOutOfTheNearestTopKWhatMayListValues()
    {
        var (service, _) = RankedWorld(valueListingFirst: 2);
        var host = new Mock<IKnowledgeGraphService> { CallBase = true };
        host
            .Setup(x => x.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int projectId, string question, DocumentAudienceScope audience, int topK, CancellationToken ct) =>
                service.GetRelevantDocChunksAsync(projectId, question, audience, topK, ct));

        var safe = await host.Object.GetRelevantDocChunksWithoutListedValuesAsync(ProjectId, Question, DocumentAudienceScope.Project, topK: 4, CancellationToken.None);

        safe.Select(x => x.ChunkId).Should().Equal(20, 21);
    }

    // The question is axis 0. First <paramref name="valueListingFirst"/> chunks of a data model section (ids from 101), then, each
    // further from the question than the one before: 20 of an overview section, 21 of an imported document, 22 of another
    // project's section, 23 of a section of an unknown type, 24 of no known origin, 25 naming a section and a document, 26
    // of the overview section. With <paramref name="safeBelow"/> only that many of the chunks from 20 on are stored.
    private static (KnowledgeGraphService Service, Func<int> ChunkQueries) RankedWorld(int valueListingFirst, int safeBelow = 7)
    {
        var page = Document(7, "Order runbook", "runbook.md", "docs:dir:docs", "https://example.test/runbook");
        var chunks = Enumerable.Range(101, valueListingFirst)
            .Select(x => new McpDocChunk { Id = x, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = $"Status values {x}." })
            .ToList();
        var below = new List<McpDocChunk>
        {
            new() { Id = 20, ProjectId = ProjectId, SourceSectionId = 12, ChunkText = "The shop sells books." },
            new() { Id = 21, ProjectId = ProjectId, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Refunds take two days." },
            new() { Id = 22, ProjectId = ProjectId, SourceSectionId = 11, ChunkText = "Of another project's section." },
            new() { Id = 23, ProjectId = ProjectId, SourceSectionId = 13, ChunkText = "Of a section of an unknown type." },
            new() { Id = 24, ProjectId = ProjectId, ChunkText = "Of no known origin." },
            new() { Id = 25, ProjectId = ProjectId, SourceSectionId = 12, ImportedDocumentId = 7, ImportedDocument = page, ChunkText = "Of both." },
            new() { Id = 26, ProjectId = ProjectId, SourceSectionId = 12, ChunkText = "Books are shipped weekly." }
        };
        chunks.AddRange(below.Take(safeBelow));

        // Rank r is at the angle whose tangent is r / 1000: the similarity falls as the rank grows.
        var embeddings = chunks
            .Select((x, i) =>
            {
                var vector = Axis(0);
                vector[1] = (i + 1) / 1000f;

                return NewDocChunkEmbedding(x.Id, vector);
            })
            .ToList();

        var queries = 0;
        var service = BuildService(new FixedEmbeddingService(Axis(0)), chunks, embeddings, () => queries++);

        return (service, () => queries);
    }

    [Test]
    public async Task GetRelevantDocChunks_WhenEmbedderUnavailable_ReturnsEmpty()
    {
        var chunks = new List<McpDocChunk>
        {
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = 10, ChunkText = RawMatchText, SortOrder = 0 }
        };
        var embeddings = new List<McpEmbedding> { NewDocChunkEmbedding(1, new float[384]) };

        var service = BuildService(new UnavailableEmbeddingService(), chunks, embeddings);

        var hits = await service.GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Project, topK: 5, CancellationToken.None);

        hits.Should().BeEmpty("no embedder => the caller falls back to char-truncated documentation");
    }

    // The in-memory search reads the running model's vectors only: the old model's are the nearest and would take every place.
    [Test]
    public async Task GetRelevantDocChunks_AfterAChangeOfModel_GivesNoPlaceToTheOldModelsVectors([Values] DocumentAudience audience, [Values("fingerprint", "name", "version")] string changed)
    {
        var running = new FakeEmbeddingService { ModelFingerprint = "model-b" };
        var question = await running.EmbedAsync(Question, CancellationToken.None);
        var old = NewDocChunkEmbedding(1, question);
        old.ModelFingerprint = CurrentEmbedding.StoredFingerprint(changed == "fingerprint" ? "model-a" : "model-b");
        old.Model = changed == "name" ? "another-model" : CurrentEmbedding.Model;
        old.EmbeddingVersion = changed == "version" ? CurrentEmbedding.Version + 1 : CurrentEmbedding.Version;
        var current = NewDocChunkEmbedding(2, question.Select(x => -x).ToArray());
        current.ModelFingerprint = CurrentEmbedding.StoredFingerprint("model-b");

        var one = await BuildService(running, TwoChunks(audience), [old, current])
            .GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Of(audience), topK: 1, CancellationToken.None);
        var none = await BuildService(running, TwoChunks(audience), [old])
            .GetRelevantDocChunksAsync(ProjectId, Question, DocumentAudienceScope.Of(audience), topK: 5, CancellationToken.None);

        one.Select(x => x.ChunkId).Should().Equal(2);
        none.Should().BeEmpty("what is not embedded by the running model is not indexed");
    }

    // Two chunks the audience is served: of generated documentation for Project, of a document open to it for the others.
    private static List<McpDocChunk> TwoChunks(DocumentAudience audience)
    {
        var page = audience == DocumentAudience.Project ? null : Document(7, "Page", "page.md", "docs:dir:docs", "https://example.test/page", audience);

        return
        [
            new() { Id = 1, ProjectId = ProjectId, SourceSectionId = page == null ? 10 : 0, ImportedDocumentId = page?.Id, ImportedDocument = page, ChunkText = "First." },
            new() { Id = 2, ProjectId = ProjectId, SourceSectionId = page == null ? 10 : 0, ImportedDocumentId = page?.Id, ImportedDocument = page, ChunkText = "Second." }
        ];
    }

    private static float[] Axis(int index)
    {
        var vector = new float[384];
        vector[index] = 1;

        return vector;
    }

    private static ProjectImportedDocument Document(int id, string title, string path, string sourceKey, string sourceUrl, DocumentAudience audience = DocumentAudience.Project) =>
        new()
        {
            Id = id,
            ProjectId = ProjectId,
            Title = title,
            Path = path,
            SourceKey = sourceKey,
            SourceUrl = sourceUrl,
            HostAudience = audience,
            ContentHash = "hash",
            Content = ""
        };

    private static McpEmbedding NewDocChunkEmbedding(int ownerId, float[] vector) =>
        new()
        {
            Id = 700 + ownerId,
            DataSourceId = 0,
            ProjectId = ProjectId,
            OwnerType = McpEmbeddingOwnerType.DocChunk,
            OwnerId = ownerId,
            EmbeddingBytes = EmbeddingCodec.ToBytes(vector),
            Model = "bge-small-en-v1.5",
            Dimensions = 384,
            EmbeddingVersion = 1
        };

    private static KnowledgeGraphService BuildService(
        IBeaconEmbeddingService embedder, List<McpDocChunk> chunks, List<McpEmbedding> embeddings, Action? onChunkQuery = null)
    {
        var sections = new List<ProjectDocumentationSection>
        {
            new()
            {
                Id = 10,
                SectionType = ProjectDocSectionType.DataModel,
                Title = "Data Model",
                Content = "",
                Documentation = new ProjectDocumentation { ProjectId = ProjectId }
            },
            new()
            {
                Id = 11,
                SectionType = ProjectDocSectionType.DataModel,
                Title = "Another project's section",
                Content = "",
                Documentation = new ProjectDocumentation { ProjectId = ProjectId + 1 }
            },
            new()
            {
                Id = 12,
                SectionType = ProjectDocSectionType.ProjectOverview,
                Title = "Overview",
                Content = "",
                Documentation = new ProjectDocumentation { ProjectId = ProjectId }
            },
            new()
            {
                Id = 13,
                SectionType = (ProjectDocSectionType)99,
                Title = "Of a type this version does not know",
                Content = "",
                Documentation = new ProjectDocumentation { ProjectId = ProjectId }
            }
        };
        var context = new DocChunkContext(BuildDbSet(embeddings).Object, BuildDbSet(chunks, onChunkQuery).Object, BuildDbSet(sections).Object);

        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(context);

        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpSettingsData { EnableSemanticRetrieval = true });

        return new KnowledgeGraphService(
            factory.Object, settings.Object, SettingsProviderMock.Unshared(settings.Object), embedder, Mock.Of<ISchemaGraphService>(x => x.GetGraphAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())
                == Task.FromResult(SchemaGraph.Build(Array.Empty<TableMetadataDto>(), Array.Empty<SchemaRelationshipEdge>()))),
            Mock.Of<IValueGroundingService>(x => x.BuildValueMatchesBlockAsync(
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<ValueGroundingTable>>(), It.IsAny<McpSettingsData>(), It.IsAny<CancellationToken>())
                == Task.FromResult("")),
            TestConfiguredDatabases.None,
            new QueryGuardrailService(),
            NullLogger<KnowledgeGraphService>.Instance);
    }

    // <paramref name="onQuery"/> runs each time a query is built on the set (its expression is read once per query).
    private static Mock<DbSet<T>> BuildDbSet<T>(IEnumerable<T> data, Action? onQuery = null) where T : class
    {
        var queryable = data.AsQueryable();
        var set = new Mock<DbSet<T>>();
        set.As<IAsyncEnumerable<T>>()
            .Setup(x => x.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
            .Returns(() => new TestAsyncEnumerator<T>(data.GetEnumerator()));
        set.As<IQueryable<T>>().Setup(x => x.Provider).Returns(new TestAsyncQueryProvider<T>(queryable.Provider));
        set.As<IQueryable<T>>().Setup(x => x.Expression).Callback(() => onQuery?.Invoke()).Returns(queryable.Expression);
        set.As<IQueryable<T>>().Setup(x => x.ElementType).Returns(queryable.ElementType);
        set.As<IQueryable<T>>().Setup(x => x.GetEnumerator()).Returns(() => data.GetEnumerator());
        return set;
    }

    private sealed class DocChunkContext : BeaconContext
    {
        private static readonly DbContextOptions<DocChunkContext> Options =
            new DbContextOptionsBuilder<DocChunkContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .Options;

        private readonly DbSet<McpEmbedding> _embeddings;
        private readonly DbSet<McpDocChunk> _chunks;
        private readonly DbSet<ProjectDocumentationSection> _sections;
        private DatabaseFacade? _database;

        public DocChunkContext(DbSet<McpEmbedding> embeddings, DbSet<McpDocChunk> chunks, DbSet<ProjectDocumentationSection> sections) : base(Options, "beacon")
        {
            _embeddings = embeddings;
            _chunks = chunks;
            _sections = sections;
        }

        public override DatabaseFacade Database => _database ??= new NonNpgsqlDatabaseFacade(this);

        public override DbSet<TEntity> Set<TEntity>() where TEntity : class
        {
            if (typeof(TEntity) == typeof(McpEmbedding))
            {
                return (DbSet<TEntity>)(object)_embeddings;
            }

            if (typeof(TEntity) == typeof(McpDocChunk))
            {
                return (DbSet<TEntity>)(object)_chunks;
            }

            if (typeof(TEntity) == typeof(ProjectDocumentationSection))
            {
                return (DbSet<TEntity>)(object)_sections;
            }

            return base.Set<TEntity>();
        }

        public override int SaveChanges() => 0;

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }

    private sealed class NonNpgsqlDatabaseFacade : DatabaseFacade
    {
        public NonNpgsqlDatabaseFacade(DbContext context) : base(context) { }

        public override string? ProviderName => "Microsoft.EntityFrameworkCore.SqlServer";
    }

    private sealed class FixedEmbeddingService(float[] vector) : IBeaconEmbeddingService
    {
        public int Dimensions => vector.Length;

        public bool IsAvailable => true;

        public Task<float[]> EmbedAsync(string text, CancellationToken ct) => Task.FromResult(vector);

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => vector).ToArray());
    }

    private sealed class UnavailableEmbeddingService : IBeaconEmbeddingService
    {
        public int Dimensions => 384;

        public bool IsAvailable => false;

        public Task<float[]> EmbedAsync(string text, CancellationToken ct) =>
            throw new InvalidOperationException("Embeddings unavailable");

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct) =>
            throw new InvalidOperationException("Embeddings unavailable");
    }
}
