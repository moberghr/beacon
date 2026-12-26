using System.Security.Claims;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Suggestions;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Core.Services.Retention;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostDocs;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// Reported gaps and suggested pairs: they wait and are never served, similar gaps are one row with a count, a curator
/// edits, accepts (over the real writer) or dismisses them, and the locks, the limits and the input rules refuse with
/// nothing stored. Every event carries ids and counts only.
/// </summary>
[TestFixture]
public class KnowledgeSuggestionTests
{
    private const int ProjectId = 7;
    private const string Question = "Sentinel: how do I export an invoice?";
    private const string Answer = "Open the sentinel invoice and choose Export.";
    private const string Link = "https://sentinel.example.com/export";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private DocsStore _store = null!;
    private KnowledgeSourceOptions _options = null!;
    private RecordingSecurityAudit _audit = null!;
    private RateLimiter _rateLimiter = null!;
    private Mock<IContentRetentionPolicy> _contentPolicy = null!;
    private Mock<IBeaconRequestPrincipal> _principal = null!;
    private Mock<TimeProvider> _time = null!;

    private List<ProjectKnowledgeSuggestion> Waiting => _store.ListFor<ProjectKnowledgeSuggestion>();

    [SetUp]
    public void SetUp()
    {
        _store = new DocsStore();
        _store.Projects.Add(new Project { Id = ProjectId, Name = "Billing" });
        _store.Projects.Add(new Project { Id = 8, Name = "Other" });
        _options = new KnowledgeSourceOptions { QuestionAnswers = { Enabled = true }, Suggestions = { Enabled = true } };
        _audit = new RecordingSecurityAudit();
        _rateLimiter = new RateLimiter();
        _contentPolicy = new Mock<IContentRetentionPolicy>();
        SetContentLock(ProjectId, locked: false);
        SetContentLock(8, locked: false);
        _principal = new Mock<IBeaconRequestPrincipal>();
        SignIn("ext-ana");
        _time = new Mock<TimeProvider>();
        _time
            .Setup(x => x.GetUtcNow())
            .Returns(Now);
    }

    [Test]
    public async Task AReportedGap_WaitsOnOneLine_AndIsNoDocument()
    {
        await Service().ReportGapAsync(ProjectId, " Sentinel: how do I\r\n export an\u200B invoice?  ", CancellationToken.None);

        var gap = Waiting.Should().ContainSingle().Subject;
        gap.Should().BeEquivalentTo(new
        {
            ProjectId,
            Kind = KnowledgeSuggestionKind.Gap,
            Question,
            Answer = (string?)null,
            Link = (string?)null,
            ReportCount = 1,
            LastReportedTime = Now.UtcDateTime
        });
        _store.Documents.Should().BeEmpty("nothing submitted is served");
        _store.Chunks.Should().BeEmpty();
        var auditEvent = _audit.Single("sentinel", "invoice", "ext-ana");
        auditEvent.Action.Should().Be(SecurityAuditActions.KnowledgeGapReported);
        auditEvent.ResourceId.Should().Be($"{gap.Id}");
        auditEvent.ProjectId.Should().Be(ProjectId);
        auditEvent.DetailsJson.Should().Be("{\"reportCount\":1}");
    }

    [Test]
    public async Task ASimilarGap_RaisesTheCount_AndKeepsTheFirstWording()
    {
        await Service().ReportGapAsync(ProjectId, Question, CancellationToken.None);
        _time
            .Setup(x => x.GetUtcNow())
            .Returns(Now.AddDays(1));

        await Service().ReportGapAsync(ProjectId, "Sentinel - exporting: export invoices", CancellationToken.None);

        var gap = Waiting.Should().ContainSingle().Subject;
        gap.Question.Should().Be(Question);
        gap.ReportCount.Should().Be(2);
        gap.CreatedTime.Should().Be(Now.UtcDateTime);
        gap.LastReportedTime.Should().Be(Now.UtcDateTime.AddDays(1));
        _audit.Of(SecurityAuditActions.KnowledgeGapReported).Select(x => x.DetailsJson)
            .Should().Equal("{\"reportCount\":1}", "{\"reportCount\":2}");
    }

    [Test]
    public async Task AnotherQuestion_AnotherProject_AndAPair_AreNeverGroupedWithAGap()
    {
        await Service().ReportGapAsync(ProjectId, Question, CancellationToken.None);

        await Service().ReportGapAsync(ProjectId, "Who approves a refund?", CancellationToken.None);
        await Service().ReportGapAsync(8, Question, CancellationToken.None);
        await Service().SuggestAsync(ProjectId, Question, Answer, null, CancellationToken.None);

        Waiting.Should().HaveCount(4).And.OnlyContain(x => x.ReportCount == 1);
    }

    [Test]
    public async Task ASuggestedPair_WaitsWithItsAnswerAndLink()
    {
        await Service().SuggestAsync(ProjectId, Question, $" {Answer}\u202E ", Link, CancellationToken.None);

        var pair = Waiting.Should().ContainSingle().Subject;
        (pair.Kind, pair.Question, pair.Answer, pair.Link).Should().Be((KnowledgeSuggestionKind.Pair, Question, Answer, Link));
        _store.Documents.Should().BeEmpty("nothing submitted is served");
        var auditEvent = _audit.Single("sentinel", "ext-ana");
        auditEvent.Action.Should().Be(SecurityAuditActions.KnowledgeSuggestionSubmitted);
        auditEvent.DetailsJson.Should().Be("{\"reportCount\":1}");
    }

    [Test]
    public async Task TextThatBreaksTheRules_IsRefused_WithoutNamingIt()
    {
        Func<Task>[] submissions =
        [
            () => Service().ReportGapAsync(ProjectId, " \n ", CancellationToken.None),
            () => Service().ReportGapAsync(ProjectId, "\u200B", CancellationToken.None),
            () => Service().ReportGapAsync(ProjectId, new string('s', 501), CancellationToken.None),
            () => Service().SuggestAsync(ProjectId, Question, " ", null, CancellationToken.None),
            () => Service().SuggestAsync(ProjectId, Question, new string('s', 8_001), null, CancellationToken.None),
            () => Service().SuggestAsync(ProjectId, Question, Answer, "http://sentinel.example.com", CancellationToken.None)
        ];

        foreach (var submission in submissions)
        {
            (await submission.Should().ThrowAsync<BeaconValidationException>()).Which.Message.Should().NotContainEquivalentOf("sentinel");
        }

        AssertNothingStored();
    }

    [Test]
    public async Task WhileTheLockIsOff_NothingIsSubmittedListedOrDecided()
    {
        Waiting.Add(Gap(50));
        _options.Suggestions.Enabled = false;

        Func<Task>[] calls =
        [
            () => Service().ReportGapAsync(ProjectId, "Another?", CancellationToken.None),
            () => Service().SuggestAsync(ProjectId, Question, Answer, null, CancellationToken.None),
            () => ListAsync(),
            () => UpdateAsync(50, "New?", null),
            () => AcceptAsync(50),
            () => DismissAsync(50)
        ];

        foreach (var call in calls)
        {
            await call.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.SuggestionsDisabledMessage);
        }

        Waiting.Should().ContainSingle();
        _audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task UnderTheProjectsContentLock_NoTextIsStored_ButWhatWaitsCanBeDecided()
    {
        Waiting.Add(Gap(50));
        Waiting.Add(Gap(51, question: "Another?"));
        SetContentLock(ProjectId, locked: true);

        var report = () => Service().ReportGapAsync(ProjectId, "New?", CancellationToken.None);
        var suggest = () => Service().SuggestAsync(ProjectId, Question, Answer, null, CancellationToken.None);
        var edit = () => UpdateAsync(50, "New?", null);

        await report.Should().ThrowAsync<BeaconConflictException>().WithMessage(WaitingSuggestions.ContentLockedMessage);
        await suggest.Should().ThrowAsync<BeaconConflictException>().WithMessage(WaitingSuggestions.ContentLockedMessage);
        await edit.Should().ThrowAsync<BeaconConflictException>().WithMessage(WaitingSuggestions.ContentLockedMessage);
        Waiting.Should().HaveCount(2);
        await Service().ReportGapAsync(8, "New?", CancellationToken.None);

        await DismissAsync(50);
        await AcceptAsync(51);
        Waiting.Should().ContainSingle().Which.ProjectId.Should().Be(8, "the other project has no lock");
    }

    [Test]
    public async Task ACaller_IsLimitedPerMinute_OverBothKinds_AndRefusedTextCounts()
    {
        _options.Suggestions.MaxPerMinute = 3;
        await Service().ReportGapAsync(ProjectId, Question, CancellationToken.None);
        await Service().SuggestAsync(ProjectId, Question, Answer, null, CancellationToken.None);
        var invalid = () => Service().ReportGapAsync(ProjectId, " ", CancellationToken.None);
        await invalid.Should().ThrowAsync<BeaconValidationException>();

        var over = () => Service().ReportGapAsync(8, "Another?", CancellationToken.None);

        await over.Should().ThrowAsync<BeaconRateLimitedException>().WithMessage(KnowledgeSuggestionService.RateLimitedMessage);
        SignIn("ext-ben");
        await over.Should().NotThrowAsync("another caller has a limit of its own");
        _principal
            .Setup(x => x.HasRequest)
            .Returns(false);
        await over.Should().NotThrowAsync("so has the host's own code");
    }

    [Test]
    public async Task AFullReviewList_RefusesNewRows_ButStillCountsAKnownGap()
    {
        _options.Suggestions.MaxWaitingPerProject = 1;
        await Service().ReportGapAsync(ProjectId, Question, CancellationToken.None);

        var another = () => Service().ReportGapAsync(ProjectId, "Who approves a refund?", CancellationToken.None);
        var pair = () => Service().SuggestAsync(ProjectId, Question, Answer, null, CancellationToken.None);

        await another.Should().ThrowAsync<BeaconConflictException>().WithMessage(KnowledgeSuggestionService.FullMessage);
        await pair.Should().ThrowAsync<BeaconConflictException>().WithMessage(KnowledgeSuggestionService.FullMessage);
        await Service().ReportGapAsync(ProjectId, Question, CancellationToken.None);
        Waiting.Should().ContainSingle().Which.ReportCount.Should().Be(2);
    }

    [Test]
    public async Task ARowWhoseTextExpired_IsNotListed_CannotBeDecided_AndMakesRoom()
    {
        _options.Suggestions.MaxWaitingPerProject = 1;
        Waiting.Add(Gap(50, question: string.Empty));

        (await ListAsync()).TotalCount.Should().Be(0);
        var accept = () => AcceptAsync(50);
        await accept.Should().ThrowAsync<BeaconNotFoundException>().WithMessage(WaitingSuggestions.NotFoundMessage);

        await Service().ReportGapAsync(ProjectId, Question, CancellationToken.None);

        Waiting.Should().ContainSingle().Which.Question.Should().Be(Question);
    }

    [Test]
    public async Task AnUnknownProject_IsNotFound()
    {
        SetContentLock(404, locked: false);

        var report = () => Service().ReportGapAsync(404, Question, CancellationToken.None);

        await report.Should().ThrowAsync<BeaconNotFoundException>().WithMessage(WaitingSuggestions.ProjectNotFoundMessage);
        AssertNothingStored();
    }

    [Test]
    public async Task TheList_PutsTheMostReportedFirst_ThenTheMostRecent_AndFiltersByKind()
    {
        Waiting.Add(Gap(50, count: 2));
        Waiting.Add(Gap(51, count: 9));
        Waiting.Add(Gap(52, count: 2, lastReported: Now.UtcDateTime.AddDays(1)));
        Waiting.Add(Pair(53));
        Waiting.Add(Gap(54, count: 99, projectId: 8));

        var all = await ListAsync();
        var pairs = await ListAsync(KnowledgeSuggestionKind.Pair);

        all.Items.Select(x => x.Id).Should().Equal(51, 52, 50, 53);
        pairs.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Id = 53, Question, Answer, Link, ReportCount = 1 });
    }

    [Test]
    public async Task Edit_KeepsTheRowWaiting_AndLetsOnlyAGapGoWithoutAnAnswer()
    {
        Waiting.Add(Gap(50, count: 4));
        Waiting.Add(Pair(51));

        await UpdateAsync(50, " Clearer sentinel? ", " ");
        var withoutAnswer = () => UpdateAsync(51, "Clearer?", null);

        var gap = Waiting.Single(x => x.Id == 50);
        (gap.Question, gap.Answer, gap.ReportCount).Should().Be(("Clearer sentinel?", null, 4));
        await withoutAnswer.Should().ThrowAsync<BeaconValidationException>().WithMessage(QuestionAnswerInput.AnswerMessage);
        Waiting.Single(x => x.Id == 51).Question.Should().Be(Question);
        var auditEvent = _audit.Single("sentinel");
        auditEvent.Action.Should().Be(SecurityAuditActions.KnowledgeSuggestionUpdated);
        auditEvent.ResourceId.Should().Be("50");
    }

    [Test]
    public async Task Accept_MakesAPairOfTheTextSent_AndRemovesTheRow()
    {
        Waiting.Add(Gap(50, count: 5));

        var saved = await AcceptAsync(50, "Edited sentinel?", "Edited answer.");

        Waiting.Should().BeEmpty();
        var document = _store.Documents.Should().ContainSingle().Subject;
        saved.Should().Be(new QuestionAnswerSaved(document.Id, false, false));
        document.Title.Should().Be("Edited sentinel?");
        document.Content.Should().Be("Edited sentinel?\n\nEdited answer.");
        _audit.Events.Select(x => x.Action).Should().Equal(
            SecurityAuditActions.KnowledgeSourceCreated,
            SecurityAuditActions.QuestionAnswerCreated,
            SecurityAuditActions.KnowledgeSuggestionAccepted);
        var accepted = _audit.Events[2];
        SecurityAuditTestKit.AssertNoPii(accepted, "sentinel", "ext-curator");
        accepted.ResourceId.Should().Be("50");
        accepted.DetailsJson.Should().Contain($"\"documentId\":{document.Id}").And.Contain("\"reportCount\":5");
    }

    [Test]
    public async Task AcceptThatCannotBeSaved_LeavesTheRowWaiting()
    {
        Waiting.Add(Gap(50));
        _store.ListFor<ProjectKnowledgeSource>().Add(new ProjectKnowledgeSource
        {
            Id = 3,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.QuestionAnswers,
            Name = QuestionAnswerSource.Name
        });
        _store.FailNextSave = new InvalidOperationException("the save failed");

        var failed = () => AcceptAsync(50);
        await failed.Should().ThrowAsync<InvalidOperationException>().WithMessage("the save failed");

        Waiting.Should().ContainSingle();
        _store.ListFor<ProjectKnowledgeSource>()[0].DisabledTime = Now.UtcDateTime;
        var disabled = () => AcceptAsync(50);
        await disabled.Should().ThrowAsync<BeaconConflictException>().WithMessage(QuestionAnswerSource.DisabledMessage);
        Waiting.Should().ContainSingle();
        _store.Documents.Should().BeEmpty();
    }

    [Test]
    public async Task ARowDecidedMeanwhile_MakesNoPair()
    {
        Waiting.Add(Gap(50));
        var writer = new RacingWriter(Writer(), () => Waiting.Clear());

        var accept = () => AcceptAsync(50, writer: writer);

        await accept.Should().ThrowAsync<BeaconNotFoundException>().WithMessage(WaitingSuggestions.NotFoundMessage);
        _store.Documents.Should().BeEmpty();
        _store.ListFor<ProjectKnowledgeSource>().Should().BeEmpty("the source of a first pair that is refused goes with it");
    }

    [Test]
    public async Task Dismiss_DeletesTheRow_AndALaterReportStartsAgain()
    {
        Waiting.Add(Gap(50, count: 3));

        await DismissAsync(50);

        Waiting.Should().BeEmpty();
        var auditEvent = _audit.Single("sentinel");
        auditEvent.Action.Should().Be(SecurityAuditActions.KnowledgeSuggestionDismissed);
        auditEvent.DetailsJson.Should().Be("{\"reportCount\":3}");
        await Service().ReportGapAsync(ProjectId, Question, CancellationToken.None);
        Waiting.Should().ContainSingle().Which.ReportCount.Should().Be(1);
    }

    [Test]
    public async Task ARowOfAnotherProject_IsNotFound()
    {
        Waiting.Add(Gap(50, projectId: 8));

        Func<Task>[] calls = [() => UpdateAsync(50, "New?", null), () => AcceptAsync(50), () => DismissAsync(50)];
        foreach (var call in calls)
        {
            await call.Should().ThrowAsync<BeaconNotFoundException>().WithMessage(WaitingSuggestions.NotFoundMessage);
        }

        Waiting.Should().ContainSingle();
        _store.Documents.Should().BeEmpty();
        _audit.Events.Should().BeEmpty();
    }

    // The statements as the database gets them: the project's row is taken first, by an update that changes nothing.
    [TestCase(false, "UPDATE beacon.projects")]
    [TestCase(true, "[beacon].[Projects]")]
    public async Task Dismiss_TakesTheProjectsRow_ThenDeletesWithinTheProject(bool sqlServer, string projects)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture())
            .ThenRowsAffected(1)
            .ThenRows([3])
            .ThenRowsAffected(1);
        await using var context = await capture.Factory().CreateDbContextAsync();

        var reportCount = await WaitingSuggestions.RemoveAsync(context, ProjectId, 50, CancellationToken.None);

        reportCount.Should().Be(3);
        capture.Commands.Should().HaveCount(3);
        capture.Commands[0].Should().StartWith("UPDATE").And.Contain(projects);
        capture.Commands[2].Should().StartWith("DELETE").And.Contain(sqlServer ? "[ProjectId]" : "project_id");
    }

    private void AssertNothingStored()
    {
        Waiting.Should().BeEmpty();
        _audit.Events.Should().BeEmpty();
    }

    private void SetContentLock(int projectId, bool locked)
    {
        _contentPolicy
            .Setup(x => x.ResolveAsync(projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ContentRetentionDecision(!locked, false));
    }

    private void SignIn(string externalId)
    {
        _principal
            .Setup(x => x.HasRequest)
            .Returns(true);
        _principal
            .Setup(x => x.User)
            .Returns(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, externalId)], "Test")));
    }

    private static ProjectKnowledgeSuggestion Gap(int id, string question = Question, int count = 1, DateTime? lastReported = null, int projectId = ProjectId)
    {
        return new ProjectKnowledgeSuggestion
        {
            Id = id,
            ProjectId = projectId,
            Kind = KnowledgeSuggestionKind.Gap,
            Question = question,
            ReportCount = count,
            CreatedTime = Now.UtcDateTime,
            LastReportedTime = lastReported ?? Now.UtcDateTime
        };
    }

    private static ProjectKnowledgeSuggestion Pair(int id)
    {
        return new ProjectKnowledgeSuggestion
        {
            Id = id,
            ProjectId = ProjectId,
            Kind = KnowledgeSuggestionKind.Pair,
            Question = Question,
            Answer = Answer,
            Link = Link,
            CreatedTime = Now.UtcDateTime,
            LastReportedTime = Now.UtcDateTime
        };
    }

    private KnowledgeSuggestionService Service()
    {
        return new KnowledgeSuggestionService(
            _store.Factory().Object,
            _contentPolicy.Object,
            _audit,
            _principal.Object,
            _rateLimiter,
            Options.Create(_options),
            _time.Object);
    }

    private Task<Beacon.Core.Helpers.PagedList<KnowledgeSuggestionItem>> ListAsync(KnowledgeSuggestionKind? kind = null)
    {
        return new GetKnowledgeSuggestionsHandler(_store.Factory().Object, Options.Create(_options))
            .HandleAsync(new GetKnowledgeSuggestionsQuery { ProjectId = ProjectId, Kind = kind }, CancellationToken.None);
    }

    private Task UpdateAsync(int suggestionId, string question, string? answer)
    {
        return new UpdateKnowledgeSuggestionHandler(_store.Factory().Object, _contentPolicy.Object, Options.Create(_options), _audit)
            .HandleAsync(new UpdateKnowledgeSuggestionCommand(ProjectId, suggestionId, question, answer, null), CancellationToken.None);
    }

    private Task<QuestionAnswerSaved> AcceptAsync(int suggestionId, string question = Question, string answer = Answer, IKnowledgeDocumentWriter? writer = null)
    {
        var handler = new AcceptKnowledgeSuggestionHandler(
            _store.Factory().Object,
            writer ?? Writer(),
            RecordingSecurityAudit.Accessor(new BeaconActor("ext-curator", false)),
            Options.Create(_options),
            _audit);

        return handler.HandleAsync(new AcceptKnowledgeSuggestionCommand(ProjectId, suggestionId, question, answer, null), CancellationToken.None);
    }

    private Task DismissAsync(int suggestionId)
    {
        return new DismissKnowledgeSuggestionHandler(_store.Factory().Object, Options.Create(_options), _audit)
            .HandleAsync(new DismissKnowledgeSuggestionCommand(ProjectId, suggestionId), CancellationToken.None);
    }

    private ImportedDocumentWriter Writer()
    {
        var settings = SettingsProviderMock.Create();
        settings
            .Setup(x => x.GetEffectiveSettingsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpSettingsData());

        return new ImportedDocumentWriter(
            _store.Factory().Object,
            settings.Object,
            _audit,
            NullLogger<ImportedDocumentWriter>.Instance,
            Mock.Of<IDocChunkIndexingService>());
    }

    // Another curator decides between the handler's check and its write.
    private sealed class RacingWriter(IKnowledgeDocumentWriter inner, Action before) : IKnowledgeDocumentWriter
    {
        public Task<ImportedDocumentWriteResult> WriteAsync(int projectId, IReadOnlyList<ImportedDocumentSet> sets, CancellationToken cancellationToken)
        {
            before();

            return inner.WriteAsync(projectId, sets, cancellationToken);
        }

        public Task<ImportedDocumentWriteResult> WriteAsync(
            int projectId,
            Func<BeaconContext, CancellationToken, Task<IReadOnlyList<ImportedDocumentSet>>> setsInTransaction,
            CancellationToken cancellationToken)
        {
            before();

            return inner.WriteAsync(projectId, setsInTransaction, cancellationToken);
        }
    }
}
