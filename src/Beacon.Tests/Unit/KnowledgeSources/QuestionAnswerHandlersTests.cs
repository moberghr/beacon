using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.Helpers;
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
/// Adding, changing, deleting and listing question-and-answer pairs, over the real writer: the first pair creates the
/// project's one source, each pair is one document of it, a disabled source and the lock refuse with nothing written, and
/// each change records one event with ids only.
/// </summary>
[TestFixture]
public class QuestionAnswerHandlersTests
{
    private const int ProjectId = 7;
    private const string Question = "Sentinel: what is an arrear?";
    private const string Answer = "A sentinel payment more than 30 days late.";
    private const string Link = "https://sentinel.example.com/arrears";

    private DocsStore _store = null!;
    private McpSettingsData _chunking = new();
    private KnowledgeSourceOptions _options = null!;
    private RecordingSecurityAudit _audit = null!;

    private List<ProjectKnowledgeSource> Sources => _store.ListFor<ProjectKnowledgeSource>();

    [SetUp]
    public void SetUp()
    {
        _chunking = new McpSettingsData();
        _store = new DocsStore();
        _store.Projects.Add(new Project { Id = ProjectId, Name = "Loans" });
        _options = new KnowledgeSourceOptions { QuestionAnswers = { Enabled = true } };
        _audit = new RecordingSecurityAudit();
    }

    [Test]
    public async Task TheFirstPair_CreatesTheProjectsSource_AndIsStoredAsOneSearchableDocument()
    {
        var saved = await CreateAsync();

        var source = Sources.Should().ContainSingle().Subject;
        source.Type.Should().Be(KnowledgeSourceType.QuestionAnswers);
        source.Name.Should().Be(QuestionAnswerSource.Name);
        source.CreatedByUserId.Should().Be("ext-curator");
        var document = _store.Documents.Should().ContainSingle().Subject;
        saved.Should().Be(new QuestionAnswerSaved(document.Id, false, false));
        document.SourceKey.Should().Be($"qa:{source.Id}");
        document.KnowledgeSourceId.Should().Be(source.Id, "a document with a source is served to agents as external text");
        document.Title.Should().Be(Question);
        document.Content.Should().Be($"{Question}\n\n{Answer}");
        document.SourceUrl.Should().Be(Link);
        document.Path.Should().MatchRegex("^[0-9a-f]{32}$", "the path says nothing about the pair");
        _store.Chunks.Should().NotBeEmpty();

        _audit.Events.Select(x => x.Action).Should().Equal(
            SecurityAuditActions.KnowledgeSourceCreated,
            SecurityAuditActions.QuestionAnswerCreated);
        foreach (var auditEvent in _audit.Events)
        {
            SecurityAuditTestKit.AssertNoPii(auditEvent, "sentinel", "ext-curator");
            auditEvent.ResourceId.Should().Be($"{source.Id}");
            auditEvent.ProjectId.Should().Be(ProjectId);
        }

        _audit.Events[1].DetailsJson.Should().Contain($"\"documentId\":{document.Id}");
    }

    [Test]
    public async Task ASecondPair_GoesIntoTheSameSource_AlsoWithTheSameQuestion()
    {
        await CreateAsync();
        await CreateAsync(answer: "Another answer.");

        Sources.Should().ContainSingle();
        _store.Documents.Should().HaveCount(2).And.OnlyContain(x => x.ArchivedTime == null);
        _audit.Of(SecurityAuditActions.KnowledgeSourceCreated).Should().ContainSingle();
    }

    [Test]
    public async Task ASourceThatAlreadyCarriesTheName_LeavesTheNewOneANumber()
    {
        Sources.Add(new ProjectKnowledgeSource
        {
            Id = 3,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Push,
            Name = "questions and answers",
            PushKey = "x"
        });
        Sources.Add(new ProjectKnowledgeSource
        {
            Id = 4,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Push,
            Name = "Questions and answers",
            PushKey = "y"
        });

        await CreateAsync();

        Sources.Single(x => x.Type == KnowledgeSourceType.QuestionAnswers).Name.Should().Be("Questions and answers 2");
    }

    [Test]
    public async Task LosingTheRaceForTheFirstPair_ReadsTheSourceAgain()
    {
        _store.FailNextSave = UniqueViolation();
        _store.OnFailedSave = () => Sources.Add(new ProjectKnowledgeSource
        {
            Id = 55,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.QuestionAnswers,
            Name = QuestionAnswerSource.Name
        });

        await CreateAsync();

        Sources.Should().ContainSingle();
        _store.Documents.Should().ContainSingle().Which.KnowledgeSourceId.Should().Be(55);
        _audit.Events.Select(x => x.Action).Should().NotContain(SecurityAuditActions.KnowledgeSourceCreated);
    }

    [Test]
    public async Task Update_ReplacesThePair_AndKeepsItsId()
    {
        var saved = await CreateAsync();

        var updated = await UpdateAsync(saved.DocumentId, " New question? ", "First line.\r\n\r\nSecond line. ", null);

        updated.DocumentId.Should().Be(saved.DocumentId);
        var document = _store.Documents.Should().ContainSingle().Subject;
        document.Title.Should().Be("New question?");
        document.Content.Should().Be("New question?\n\nFirst line.\n\nSecond line.");
        document.SourceUrl.Should().BeNull();
        QuestionAnswerInput.AnswerOf(document.Title, document.Content).Should().Be("First line.\n\nSecond line.");
        _audit.Of(SecurityAuditActions.QuestionAnswerUpdated).Should().ContainSingle()
            .Which.DetailsJson.Should().Contain($"\"documentId\":{saved.DocumentId}");
    }

    [Test]
    public async Task SavingAPairAsItWas_ChangesAndRecordsNothing()
    {
        var saved = await CreateAsync();
        var saves = _store.SaveCount;

        await UpdateAsync(saved.DocumentId, Question, Answer, Link);

        _store.SaveCount.Should().Be(saves);
        _audit.Of(SecurityAuditActions.QuestionAnswerUpdated).Should().BeEmpty();
    }

    [Test]
    public async Task Delete_ArchivesThePair_WipesItsText_DropsItsChunks_AndLeavesTheOthers()
    {
        var first = await CreateAsync();
        var second = await CreateAsync(question: "Another?");

        await DeleteAsync(first.DocumentId);

        var deleted = _store.Documents.Single(x => x.Id == first.DocumentId);
        deleted.ArchivedTime.Should().NotBeNull();
        deleted.Title.Should().Be(KnowledgeSourceRemoval.RemovedTitle);
        deleted.Content.Should().BeEmpty();
        deleted.ContentHash.Should().BeEmpty();
        deleted.SourceUrl.Should().BeNull();
        var kept = _store.Documents.Single(x => x.Id == second.DocumentId);
        kept.ArchivedTime.Should().BeNull();
        kept.Content.Should().Be($"Another?\n\n{Answer}");
        _store.Chunks.Should().NotBeEmpty().And.OnlyContain(x => x.ImportedDocumentId == second.DocumentId);
        var auditEvent = _audit.Of(SecurityAuditActions.QuestionAnswerDeleted).Should().ContainSingle().Subject;
        SecurityAuditTestKit.AssertNoPii(auditEvent, "sentinel");
        auditEvent.DetailsJson.Should().Contain($"\"documentId\":{first.DocumentId}");
    }

    [Test]
    public async Task AddingAndDeletingInALoop_DoesNotGrowTheStoredContent()
    {
        for (var i = 0; i < 25; i++)
        {
            var saved = await CreateAsync();
            await DeleteAsync(saved.DocumentId);
        }

        _store.Documents.Should().HaveCount(25).And.OnlyContain(x => x.ArchivedTime != null);
        _store.Documents.Sum(x => x.Content.Length).Should().Be(0);
        _store.Chunks.Should().BeEmpty();
    }

    [Test]
    public async Task APairOfAnotherProject_AndADocumentThatIsNoPair_AreNotFound()
    {
        var saved = await CreateAsync();
        Sources.Add(new ProjectKnowledgeSource { Id = 5, ProjectId = ProjectId, Type = KnowledgeSourceType.Push, Name = "CRM", PushKey = "crm" });
        _store.Documents.Add(new ProjectImportedDocument
        {
            Id = 90,
            ProjectId = ProjectId,
            SourceKey = "push:5",
            KnowledgeSourceId = 5,
            KnowledgeSource = Sources[^1],
            Path = "a.md",
            Title = "Pushed",
            Content = "Pushed text.",
            ContentHash = "x"
        });

        foreach (var (projectId, documentId) in new[] { (8, saved.DocumentId), (ProjectId, 90), (ProjectId, 404) })
        {
            var update = () => UpdateAsync(documentId, "q", "a", null, projectId);
            var delete = () => DeleteAsync(documentId, projectId);

            await update.Should().ThrowAsync<BeaconNotFoundException>().WithMessage(QuestionAnswerSource.PairNotFoundMessage);
            await delete.Should().ThrowAsync<BeaconNotFoundException>().WithMessage(QuestionAnswerSource.PairNotFoundMessage);
        }

        _store.Documents.Should().OnlyContain(x => x.ArchivedTime == null);
        _store.Documents.Single(x => x.Id == 90).Content.Should().Be("Pushed text.");
    }

    [Test]
    public async Task AMissingProject_IsNotFound_AndGetsNoSource()
    {
        var create = () => CreateHandler().HandleAsync(new CreateQuestionAnswerCommand(99, Question, Answer, null), CancellationToken.None);

        await create.Should().ThrowAsync<BeaconNotFoundException>();
        Sources.Should().BeEmpty();
    }

    [Test]
    public async Task WhileTheSourceIsDisabled_EveryChangeIsRefused_AndTheListIsEmpty()
    {
        var saved = await CreateAsync();
        var saves = _store.SaveCount;
        Sources[0].DisabledTime = DateTime.UtcNow;

        var create = () => CreateAsync();
        var update = () => UpdateAsync(saved.DocumentId, "q", "a", null);
        var delete = () => DeleteAsync(saved.DocumentId);

        await create.Should().ThrowAsync<BeaconConflictException>().WithMessage(QuestionAnswerSource.DisabledMessage);
        await update.Should().ThrowAsync<BeaconConflictException>().WithMessage(QuestionAnswerSource.DisabledMessage);
        await delete.Should().ThrowAsync<BeaconConflictException>().WithMessage(QuestionAnswerSource.DisabledMessage);
        _store.SaveCount.Should().Be(saves);
        (await ListAsync()).Items.Should().BeEmpty();
    }

    [Test]
    public async Task WhileTheLockIsOff_EveryChangeIsRefused_WhoeverAsks()
    {
        var saved = await CreateAsync();
        var saves = _store.SaveCount;
        _options.QuestionAnswers.Enabled = false;
        _options.Enabled = true;
        _options.Push.Enabled = true;

        var create = () => CreateAsync();
        var update = () => UpdateAsync(saved.DocumentId, "q", "a", null);
        var delete = () => DeleteAsync(saved.DocumentId);

        await create.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.QuestionAnswersDisabledMessage);
        await update.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.QuestionAnswersDisabledMessage);
        await delete.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.QuestionAnswersDisabledMessage);
        _store.SaveCount.Should().Be(saves);
    }

    [Test]
    public async Task APairPastTheProjectsLimit_IsRefused_AndADeletedOneMakesRoom()
    {
        _options.QuestionAnswers.MaxPairsPerProject = 1;
        var first = await CreateAsync();

        var create = () => CreateAsync(question: "Another?");
        await create.Should().ThrowAsync<Exception>().Where(x => x is BeaconValidationException || x is BeaconConflictException);
        _store.Documents.Where(x => x.ArchivedTime == null).Should().ContainSingle();

        await UpdateAsync(first.DocumentId, Question, "A longer answer than before, at the limit.", null);
        await DeleteAsync(first.DocumentId);
        await CreateAsync(question: "Another?");
        _store.Documents.Where(x => x.ArchivedTime == null).Should().ContainSingle().Which.Title.Should().Be("Another?");
    }

    [Test]
    public async Task TheList_ReturnsTheAnswerWithoutTheQuestion_ByQuestion_AndSearchesBoth()
    {
        await CreateAsync(question: "Zebra?", answer: "Stripes.");
        await CreateAsync(question: "Apple?", answer: "Fruit, with ZEBRA skin.", link: null);
        await CreateAsync(question: "Moon?", answer: "Rock.");

        var all = await ListAsync();
        var found = await ListAsync(" zebra ");

        all.Items.Select(x => x.Question).Should().Equal("Apple?", "Moon?", "Zebra?");
        all.Items[0].Answer.Should().Be("Fruit, with ZEBRA skin.");
        all.Items[0].Link.Should().BeNull();
        all.Items[2].Link.Should().Be(Link);
        found.Items.Select(x => x.Question).Should().Equal("Apple?", "Zebra?");
    }

    [TestCase(null)]
    [TestCase("  ")]
    [TestCase("two\nlines")]
    [TestCase("a\0b")]
    public async Task ABadQuestion_IsRefused_BeforeASourceIsCreated(string? question)
    {
        var create = () => CreateAsync(question: question!);

        await create.Should().ThrowAsync<BeaconValidationException>().WithMessage(QuestionAnswerInput.QuestionMessage);
        Sources.Should().BeEmpty();
    }

    [TestCase(null)]
    [TestCase(" \n ")]
    [TestCase("a\0b")]
    public async Task ABadAnswer_IsRefused_BeforeASourceIsCreated(string? answer)
    {
        var create = () => CreateAsync(answer: answer!);

        await create.Should().ThrowAsync<BeaconValidationException>().WithMessage(QuestionAnswerInput.AnswerMessage);
        Sources.Should().BeEmpty();
    }

    [Test]
    public async Task TheLengthLimits_HoldAtTheirEdge()
    {
        _options.QuestionAnswers.MaxAnswerLength = 10;
        var longest = new string('q', QuestionAnswerInput.MaxQuestionLength);

        await CreateAsync(question: longest, answer: new string('a', 10));
        var longQuestion = () => CreateAsync(question: longest + "q", answer: "a");
        var longAnswer = () => CreateAsync(answer: new string('a', 11));
        var badLink = () => CreateAsync(answer: "a", link: "http://example.com");

        await longQuestion.Should().ThrowAsync<BeaconValidationException>();
        await longAnswer.Should().ThrowAsync<BeaconValidationException>().WithMessage("*at most 10 characters*");
        await badLink.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.LinkMessage);
        _store.Documents.Should().ContainSingle();
    }

    [Test]
    public async Task APairWhoseChunksAreTooManyOrTooLarge_IsRefusedOnCreateAndUpdate()
    {
        _options.QuestionAnswers.MaxAnswerLength = KnowledgeSourceQuestionAnswerOptions.MaxAllowedAnswerLength;
        var saved = await CreateAsync();
        var saves = _store.SaveCount;

        // 50,000 sentences: 25,001 chunks holding 2.3 GiB.
        var many = string.Join(' ', Enumerable.Repeat(".", 50_000));
        _chunking = new McpSettingsData { DocChunkWindowSentences = 25_000, DocChunkOverlapSentences = 24_999 };
        await RefusedAsync(many, "*more than the 2000 search chunks*");

        // 2,400 sentences of 40 characters: 1,201 chunks, few enough, holding 59 million characters.
        var large = string.Join(' ', Enumerable.Repeat(new string('a', 39) + ".", 2_400));
        _chunking = new McpSettingsData { DocChunkWindowSentences = 1_200, DocChunkOverlapSentences = 1_199 };
        await RefusedAsync(large, "*more than the 1608032 characters*");

        _store.SaveCount.Should().Be(saves);
        _store.Documents.Should().ContainSingle();

        // At the default chunk settings the same answer is stored.
        _chunking = new McpSettingsData();
        await UpdateAsync(saved.DocumentId, Question, large, null);
        _store.Documents.Single().Content.Should().EndWith(large);

        async Task RefusedAsync(string answer, string message)
        {
            var create = () => CreateAsync("Another question?", answer);
            var update = () => UpdateAsync(saved.DocumentId, Question, answer, null);

            await create.Should().ThrowAsync<BeaconValidationException>().WithMessage(message);
            await update.Should().ThrowAsync<BeaconValidationException>().WithMessage(message);
        }
    }

    [Test]
    public async Task ARefusedFirstPair_LeavesNoSourceBehind()
    {
        _options.QuestionAnswers.MaxAnswerLength = KnowledgeSourceQuestionAnswerOptions.MaxAllowedAnswerLength;
        _chunking = new McpSettingsData { DocChunkWindowSentences = 25_000, DocChunkOverlapSentences = 24_999 };
        var inTransaction = new List<bool>();
        var create = () => CreateAsync(answer: string.Join(' ', Enumerable.Repeat(".", 50_000)), onSaving: x => inTransaction.Add(x.Database.CurrentTransaction != null));

        await create.Should().ThrowAsync<BeaconValidationException>().WithMessage("*more than the 2000 search chunks*");

        Sources.Should().BeEmpty("the source is created in the pair's transaction, which the refusal rolls back");
        _store.Documents.Should().BeEmpty();
        inTransaction.Should().Equal([true], "the source's save, and with it its event, is part of that transaction");

        // The next pair creates the source as a first pair does.
        _chunking = new McpSettingsData();
        await CreateAsync();

        Sources.Should().ContainSingle();
        _store.Documents.Should().ContainSingle();
    }

    [Test]
    public async Task AFirstPairWhoseSaveFails_LeavesNoSourceBehind()
    {
        var inTransaction = new List<bool>();
        var create = () => CreateAsync(onSaving: x =>
        {
            inTransaction.Add(x.Database.CurrentTransaction != null);
            if (inTransaction.Count == 2)
            {
                throw new InvalidOperationException("the pair's save");
            }
        });

        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("the pair's save");

        Sources.Should().BeEmpty();
        _store.Documents.Should().BeEmpty();
        _store.Chunks.Should().BeEmpty();
        inTransaction.Should().Equal(true, true);
    }

    [Test]
    public async Task LosingTheRaceForTheFirstPairEveryTime_IsAConflict_WithNothingWritten()
    {
        var create = () => CreateAsync(onSaving: _ => throw UniqueViolation());

        await create.Should().ThrowAsync<BeaconConflictException>().WithMessage("*try again*");

        Sources.Should().BeEmpty();
        _store.Documents.Should().BeEmpty();
    }

    private static DbUpdateException UniqueViolation()
    {
        return new DbUpdateException("duplicate key", new Npgsql.PostgresException("duplicate key", "ERROR", "ERROR", "23505"));
    }

    private Task<QuestionAnswerSaved> CreateAsync(string question = Question, string answer = Answer, string? link = Link, Action<DocsTestContext>? onSaving = null)
    {
        return CreateHandler(onSaving).HandleAsync(new CreateQuestionAnswerCommand(ProjectId, question, answer, link), CancellationToken.None);
    }

    private Task<QuestionAnswerSaved> UpdateAsync(int documentId, string question, string answer, string? link, int projectId = ProjectId)
    {
        var handler = new UpdateQuestionAnswerHandler(_store.Factory().Object, Writer(), Options.Create(_options), _audit);

        return handler.HandleAsync(new UpdateQuestionAnswerCommand(projectId, documentId, question, answer, link), CancellationToken.None);
    }

    private Task DeleteAsync(int documentId, int projectId = ProjectId)
    {
        var handler = new DeleteQuestionAnswerHandler(_store.Factory().Object, Writer(), Options.Create(_options), _audit);

        return handler.HandleAsync(new DeleteQuestionAnswerCommand(projectId, documentId), CancellationToken.None);
    }

    private Task<PagedList<QuestionAnswerItem>> ListAsync(string? search = null)
    {
        return new GetQuestionAnswersHandler(_store.Factory().Object, TestAudiences.Project).HandleAsync(new GetQuestionAnswersQuery { ProjectId = ProjectId, Search = search }, CancellationToken.None);
    }

    private CreateQuestionAnswerHandler CreateHandler(Action<DocsTestContext>? onSaving = null)
    {
        return new CreateQuestionAnswerHandler(
            _store.Factory().Object,
            Writer(onSaving),
            RecordingSecurityAudit.Accessor(new BeaconActor("ext-curator", false)),
            Options.Create(_options),
            _audit);
    }

    // onSaving sees each save of the writer's context just before it is made.
    private ImportedDocumentWriter Writer(Action<DocsTestContext>? onSaving = null)
    {
        var factory = new Mock<IDbContextFactory<Beacon.Core.Data.BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var context = new DocsTestContext(_store);
                context.Saving += () => onSaving?.Invoke(context);

                return context;
            });

        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetEffectiveSettingsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _chunking);

        return new ImportedDocumentWriter(
            factory.Object,
            settings.Object,
            _audit,
            NullLogger<ImportedDocumentWriter>.Instance,
            Mock.Of<IDocChunkIndexingService>());
    }
}
