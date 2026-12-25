using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Core.Services.Retention;
using Beacon.Core.Services.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Beacon.Core.KnowledgeSources.Suggestions;

/// <summary>
/// Hands a project's curators what an application learned while answering questions: a question the knowledge did not
/// answer, or a question with an answer someone wrote. Nothing submitted is served; it waits in the review list on the
/// project's Knowledge tab. For host code, and behind the REST routes. It checks the deployment lock, the caller's rate
/// limit, the project's content lock and the text, but not project access: the REST routes check that first, and host code
/// decides itself which project it submits to.
/// </summary>
public interface IKnowledgeSuggestionService
{
    /// <summary>
    /// Reports a question the project's knowledge did not answer (line breaks become spaces, at most 500 characters). One
    /// that is similar to a gap already waiting raises that gap's count and is not stored.
    /// </summary>
    Task ReportGapAsync(int projectId, string question, CancellationToken cancellationToken);

    /// <summary>Suggests a question-and-answer pair (the answer in Markdown, <paramref name="link"/> an https URL or null).</summary>
    Task SuggestAsync(int projectId, string question, string answer, string? link, CancellationToken cancellationToken);
}

internal sealed class KnowledgeSuggestionService(
    IDbContextFactory<BeaconContext> contextFactory,
    IContentRetentionPolicy contentRetentionPolicy,
    ISecurityAuditRecorder securityAudit,
    IBeaconRequestPrincipal requestPrincipal,
    RateLimiter rateLimiter,
    IOptions<KnowledgeSourceOptions> options,
    TimeProvider timeProvider) : IKnowledgeSuggestionService
{
    internal const string RateLimitedMessage = "Too many knowledge suggestions from this caller: try again in a minute.";

    internal const string FullMessage = "Too many suggestions are waiting for a review in this project.";

    // Host code that runs without a request (a background job) is one caller.
    private const string InProcessPartition = "in-process";

    public Task ReportGapAsync(int projectId, string question, CancellationToken cancellationToken)
    {
        return SubmitAsync(
            projectId,
            () => new SubmittedText(KnowledgeSuggestionKind.Gap, QuestionAnswerInput.Question(OneLine(question)), null, null),
            cancellationToken);
    }

    public Task SuggestAsync(int projectId, string question, string answer, string? link, CancellationToken cancellationToken)
    {
        return SubmitAsync(
            projectId,
            () =>
            {
                var text = QuestionAnswerInput.Text(OneLine(question), Visible(answer), link, options.Value.QuestionAnswers);

                return new SubmittedText(KnowledgeSuggestionKind.Pair, text.Question, text.Answer, text.Link);
            },
            cancellationToken);
    }

    private async Task SubmitAsync(int projectId, Func<SubmittedText> check, CancellationToken cancellationToken)
    {
        var settings = options.Value.Suggestions;
        WaitingSuggestions.RequireEnabled(options.Value);
        RequirePermit(settings);
        var text = check();
        await WaitingSuggestions.RequireContentAllowedAsync(contentRetentionPolicy, projectId, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var strategy = context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            await StoreAsync(context, projectId, text, settings.MaxWaitingPerProject, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
    }

    // Under the project's row lock, so two reports of one gap never make two rows and the limit holds.
    private async Task StoreAsync(BeaconContext context, int projectId, SubmittedText text, int maxWaiting, CancellationToken cancellationToken)
    {
        await WaitingSuggestions.TakeProjectAsync(context, projectId, cancellationToken);

        // A row whose text the content expiry cleared can no longer be reviewed.
        await context.ProjectKnowledgeSuggestions
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Question == string.Empty)
            .ExecuteDeleteAsync(cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (text.Kind == KnowledgeSuggestionKind.Gap
            && await SimilarGapAsync(context, projectId, text.Question, cancellationToken) is { } similar)
        {
            similar.ReportCount++;
            similar.LastReportedTime = now;
            await securityAudit.SaveWithEventsAsync(context, () => [Submitted(similar)], cancellationToken);

            return;
        }

        var waiting = await WaitingSuggestions.Of(context, projectId)
            .CountAsync(cancellationToken);
        if (waiting >= maxWaiting)
        {
            throw new BeaconConflictException(FullMessage);
        }

        var suggestion = new ProjectKnowledgeSuggestion
        {
            ProjectId = projectId,
            Kind = text.Kind,
            Question = text.Question,
            Answer = text.Answer,
            Link = text.Link,
            CreatedTime = now,
            LastReportedTime = now
        };

        context.ProjectKnowledgeSuggestions.Add(suggestion);
        await securityAudit.SaveWithEventsAsync(context, () => [Submitted(suggestion)], cancellationToken);
    }

    private static async Task<ProjectKnowledgeSuggestion?> SimilarGapAsync(
        BeaconContext context,
        int projectId,
        string question,
        CancellationToken cancellationToken)
    {
        var gaps = await WaitingSuggestions.Of(context, projectId)
            .Where(x => x.Kind == KnowledgeSuggestionKind.Gap)
            .Select(x =>
                new
                {
                    x.Id,
                    x.Question
                })
            .ToListAsync(cancellationToken);
        var similarId = KnowledgeGapSimilarity.MostSimilar(question, gaps.Select(x => (x.Id, x.Question)));
        if (similarId == null)
        {
            return null;
        }

        return await context.ProjectKnowledgeSuggestions
            .Where(x => x.Id == similarId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static SecurityAuditEntry Submitted(ProjectKnowledgeSuggestion suggestion)
    {
        var action = suggestion.Kind == KnowledgeSuggestionKind.Gap
            ? SecurityAuditActions.KnowledgeGapReported
            : SecurityAuditActions.KnowledgeSuggestionSubmitted;

        return new SecurityAuditEntry(action)
            .On(SecurityAuditResources.KnowledgeSuggestion, suggestion.Id)
            .InProject(suggestion.ProjectId)
            .With(new SecurityAuditDetails()
                .Add("reportCount", suggestion.ReportCount));
    }

    private void RequirePermit(KnowledgeSourceSuggestionOptions settings)
    {
        var caller = requestPrincipal.HasRequest
            ? RateLimitPartitions.Of(requestPrincipal.User, null)
            : InProcessPartition;
        if (!rateLimiter.IsAllowed($"knowledge-suggestions:{caller}", settings.MaxPerMinute, TimeSpan.FromMinutes(1)))
        {
            throw new BeaconRateLimitedException(RateLimitedMessage);
        }
    }

    // A person's question may span lines; it is stored on one.
    private static string? OneLine(string? text)
    {
        return Visible(text) is { } visible
            ? string.Join(' ', visible.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            : null;
    }

    // The curator decides on what the screen shows, so characters it does not show are not stored.
    private static string? Visible(string? text)
    {
        return text == null ? null : GroundingText.WithoutHiddenCharacters(text);
    }

    private sealed record SubmittedText(KnowledgeSuggestionKind Kind, string Question, string? Answer, string? Link)
    {
        // The compiler-generated ToString prints every member; submitted text never reaches a log (§1.11).
        private bool PrintMembers(System.Text.StringBuilder builder)
        {
            builder.Append($"Kind = {Kind}, Question = {RedactedPrint.Of(Question)}, Answer = {RedactedPrint.Of(Answer)}, Link = {RedactedPrint.Of(Link)}");

            return true;
        }
    }
}
