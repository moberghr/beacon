using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Beacon.Core.ChangeApprovals;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Handlers.ApiKeys;
using Beacon.Core.Handlers.DataQuality.GetEvaluationHistory;
using Beacon.Core.Handlers.McpEval;
using Beacon.Core.Handlers.Projects;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Core.Services.Security;
using Beacon.MCP.Tools;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

[TestFixture]
public class PlatformInputCapTests
{
    [TestCase(int.MaxValue, InputLimits.MaxListTake)]
    [TestCase(-5, 1)]
    [TestCase(0, 1)]
    [TestCase(50, 50)]
    public async Task EvaluationHistory_ClampsTake(int take, int expected)
    {
        var service = new Mock<IDataQualityEvaluationService>();
        service
            .Setup(x => x.GetEvaluationHistoryAsync(7, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        await new GetEvaluationHistoryHandler(service.Object)
            .HandleAsync(new GetEvaluationHistoryQuery(7, take), CancellationToken.None);

        service.Verify(x => x.GetEvaluationHistoryAsync(7, expected, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task GoldenCaseEdit_WithOversizedFields_IsRefused()
    {
        var handler = new UpdateGoldenCaseHandler(
            null!,
            Mock.Of<IGroundingSqlCheck>(),
            null!,
            null!,
            NullLogger<UpdateGoldenCaseHandler>.Instance);

        var question = () => handler.HandleAsync(new UpdateGoldenCaseCommand { Id = 1, Question = new string('q', InputLimits.GoldenQuestionMaxLength + 1) }, CancellationToken.None);
        var sql = () => handler.HandleAsync(new UpdateGoldenCaseCommand { Id = 1, GoldSql = new string('s', InputLimits.GoldenSqlMaxLength + 1) }, CancellationToken.None);
        var notes = () => handler.HandleAsync(new UpdateGoldenCaseCommand { Id = 1, Notes = new string('n', InputLimits.GoldenNotesMaxLength + 1) }, CancellationToken.None);

        await question.Should().ThrowAsync<BeaconValidationException>();
        await sql.Should().ThrowAsync<BeaconValidationException>();
        await notes.Should().ThrowAsync<BeaconValidationException>();
    }

    [Test]
    public async Task GoldenPromotion_WithOversizedNotes_IsRefused()
    {
        var handler = new PromoteSignalToGoldenHandler(
            null!,
            Mock.Of<IGroundingSqlCheck>(),
            Mock.Of<IMcpEvalService>(MockBehavior.Strict),
            null!,
            null!,
            NullLogger<PromoteSignalToGoldenHandler>.Instance);

        var act = () => handler.HandleAsync(new PromoteSignalToGoldenCommand(1, "hash", new string('n', InputLimits.GoldenNotesMaxLength + 1)), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconValidationException>();
    }

    // A name, description, repository URL, key name or comment longer than its column is a 400 naming the field and the
    // limit, never the value, before anything is read or written (the save would otherwise fail as a 500).
    [Test]
    public void InputLimits_AreTheColumnLengths()
    {
        using var context = NpgsqlTestContext.Create();

        MaxLengthOf<Project>(context, nameof(Project.Name)).Should().Be(InputLimits.ProjectNameMaxLength);
        MaxLengthOf<Project>(context, nameof(Project.Description)).Should().Be(InputLimits.ProjectDescriptionMaxLength);
        MaxLengthOf<GitHubRepository>(context, nameof(GitHubRepository.RepositoryUrl)).Should().Be(InputLimits.RepositoryUrlMaxLength);
        MaxLengthOf<ApiKeyCredential>(context, nameof(ApiKeyCredential.Name)).Should().Be(InputLimits.ApiKeyNameMaxLength);
        MaxLengthOf<ChangeApprovalRequest>(context, nameof(ChangeApprovalRequest.ReviewComment)).Should().Be(InputLimits.ReviewCommentMaxLength);
        MaxLengthOf<QueryApprovalRequest>(context, nameof(QueryApprovalRequest.ReviewComment)).Should().Be(InputLimits.ReviewCommentMaxLength);
    }

    [TestCase(null, "A project name is required.")]
    [TestCase("   ", "A project name is required.")]
    public async Task ProjectCreate_WithoutAName_IsRefused(string? name, string message)
    {
        var act = () => ProjectHandler().HandleAsync(new CreateProjectCommand(name!, null, null, null), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconValidationException>().WithMessage(message);
    }

    [Test]
    public async Task ProjectCreate_WithOversizedFields_IsRefused_NamingTheLimitNotTheValue()
    {
        var name = new string('n', InputLimits.ProjectNameMaxLength + 1);
        var description = new string('d', InputLimits.ProjectDescriptionMaxLength + 1);
        var url = "https://example.com/" + new string('u', InputLimits.RepositoryUrlMaxLength);

        var longName = () => ProjectHandler().HandleAsync(new CreateProjectCommand(name, null, null, null), CancellationToken.None);
        var longDescription = () => ProjectHandler().HandleAsync(new CreateProjectCommand("orders", description, null, null), CancellationToken.None);
        var longUrl = () => ProjectHandler().HandleAsync(new CreateProjectCommand("orders", null, null, ["https://example.com/a", url]), CancellationToken.None);

        (await longName.Should().ThrowAsync<BeaconValidationException>()).Which.Message
            .Should().Be($"The project name is longer than {InputLimits.ProjectNameMaxLength} characters.");
        (await longDescription.Should().ThrowAsync<BeaconValidationException>()).Which.Message
            .Should().Be($"The project description is longer than {InputLimits.ProjectDescriptionMaxLength} characters.");
        (await longUrl.Should().ThrowAsync<BeaconValidationException>()).Which.Message
            .Should().Be($"A repository URL is longer than {InputLimits.RepositoryUrlMaxLength} characters.");
    }

    [TestCase(null, "An API key name is required.")]
    [TestCase("", "An API key name is required.")]
    [TestCase("oversized", "The API key name is longer than 200 characters.")]
    public async Task ApiKeyCreate_WithoutANameOrWithAnOversizedOne_IsRefused(string? name, string message)
    {
        var handler = new CreateApiKeyHandler(
            Mock.Of<IApiKeyService>(MockBehavior.Strict),
            Mock.Of<IUserManagementService>(MockBehavior.Strict),
            null!,
            null!,
            null!,
            null!);
        var requested = name == "oversized" ? new string('k', InputLimits.ApiKeyNameMaxLength + 1) : name;

        var act = () => handler.HandleAsync(new CreateApiKeyCommand(requested!, ["Read"], [1], null), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconValidationException>().WithMessage(message);
    }

    [Test]
    public async Task ChangeRequestDecision_WithAnOversizedComment_IsRefused_BeforeAnythingIsRead()
    {
        var service = new ChangeApprovalService(
            Mock.Of<IDbContextFactory<BeaconContext>>(MockBehavior.Strict),
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            NullLogger<ChangeApprovalService>.Instance);
        var comment = new string('c', InputLimits.ReviewCommentMaxLength + 1);

        var approve = () => service.ApproveAsync(1, comment, "hash", CancellationToken.None);
        var reject = () => service.RejectAsync(1, comment, CancellationToken.None);

        await approve.Should().ThrowAsync<BeaconValidationException>().WithMessage($"The comment is longer than {InputLimits.ReviewCommentMaxLength} characters.");
        await reject.Should().ThrowAsync<BeaconValidationException>().WithMessage($"The comment is longer than {InputLimits.ReviewCommentMaxLength} characters.");
    }

    [Test]
    public async Task QueryApprovalDecision_WithAnOversizedComment_IsRefused_BeforeAnythingIsRead()
    {
        var service = TestQueryServices.ApprovalService(Mock.Of<IDbContextFactory<BeaconContext>>(MockBehavior.Strict));
        var comment = new string('c', InputLimits.ReviewCommentMaxLength + 1);

        var approve = () => service.ApproveAsync(1, comment, "hash", CancellationToken.None);
        var reject = () => service.RejectAsync(1, comment, CancellationToken.None);

        await approve.Should().ThrowAsync<BeaconValidationException>().WithMessage($"The comment is longer than {InputLimits.ReviewCommentMaxLength} characters.");
        await reject.Should().ThrowAsync<BeaconValidationException>().WithMessage($"The comment is longer than {InputLimits.ReviewCommentMaxLength} characters.");
    }

    [TestCase(1)]
    [TestCase(10)]
    [TestCase(59)]
    [TestCase(80)]
    public void ByteBudget_NeverReturnsOverBudget(int budget)
    {
        var result = ToolHelper.WithinByteBudget(new string('a', 5000), budget);

        JsonSerializer.Serialize(result).Length.Should().BeLessThanOrEqualTo(budget + 2);
        System.Text.Encoding.UTF8.GetByteCount(result).Should().BeLessThanOrEqualTo(budget);
    }

    [Test]
    public void ByteBudget_CountsTheEscapedSize()
    {
        var text = new string('\n', 1000) + new string('"', 1000);

        var result = ToolHelper.WithinByteBudget(text, 500);

        var wire = JsonSerializer.Serialize(result);
        (System.Text.Encoding.UTF8.GetByteCount(wire) - 2).Should().BeLessThanOrEqualTo(500);
    }

    // Refused before any dependency is used: nothing is read, written or resolved.
    private static CreateProjectHandler ProjectHandler() =>
        new(
            Mock.Of<IDbContextFactory<BeaconContext>>(MockBehavior.Strict),
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            NullLogger<CreateProjectHandler>.Instance);

    private static int? MaxLengthOf<T>(BeaconContext context, string property) =>
        context.Model.FindEntityType(typeof(T))!.FindProperty(property)!.GetMaxLength();
}
