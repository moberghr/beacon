using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.KnowledgeSources.Suggestions;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class GetKnowledgeSuggestionsHandler(IDbContextFactory<BeaconContext> contextFactory, IOptions<KnowledgeSourceOptions> options)
    : IRequestHandler<GetKnowledgeSuggestionsQuery, PagedList<KnowledgeSuggestionItem>>
{
    // The most reported first, then the most recent.
    internal const string DefaultSort = "-reportCount,-lastReportedTime";

    public async Task<PagedList<KnowledgeSuggestionItem>> HandleAsync(GetKnowledgeSuggestionsQuery request, CancellationToken cancellationToken)
    {
        WaitingSuggestions.RequireEnabled(options.Value);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await ListQuery(context, request.ProjectId, request.Kind)
            .ToPagedListAsync(request, cancellationToken, defaultSort: DefaultSort);
    }

    internal static IQueryable<KnowledgeSuggestionItem> ListQuery(BeaconContext context, int projectId, KnowledgeSuggestionKind? kind)
    {
        var waiting = WaitingSuggestions.Of(context, projectId);
        if (kind != null)
        {
            waiting = waiting.Where(x => x.Kind == kind);
        }

        return waiting
            .Select(x =>
                new KnowledgeSuggestionItem
                {
                    Id = x.Id,
                    Kind = x.Kind,
                    Question = x.Question,
                    Answer = x.Answer,
                    Link = x.Link,
                    ReportCount = x.ReportCount,
                    CreatedTime = x.CreatedTime,
                    LastReportedTime = x.LastReportedTime
                });
    }
}

/// <summary>
/// The reported gaps and suggested pairs waiting for a review in a project, a page at a time (20 by default), the most
/// reported first. Untrusted text that may hold personal data, so it needs Curate: the project's curators only.
/// </summary>
public record GetKnowledgeSuggestionsQuery : ListRequest, IRequest<PagedList<KnowledgeSuggestionItem>>, IProjectAuthorizedRequest
{
    public int ProjectId { get; init; }

    public KnowledgeSuggestionKind? Kind { get; init; }

    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Curate)
    ];
}

public sealed record KnowledgeSuggestionItem
{
    public int Id { get; init; }

    public KnowledgeSuggestionKind Kind { get; init; }

    public string Question { get; init; } = string.Empty;

    /// <summary>Markdown; null on a gap no curator has drafted an answer for.</summary>
    public string? Answer { get; init; }

    public string? Link { get; init; }

    /// <summary>How many reports it stands for; more than 1 only for a gap.</summary>
    public int ReportCount { get; init; }

    public DateTime CreatedTime { get; init; }

    public DateTime LastReportedTime { get; init; }

    // The compiler-generated ToString prints every member; submitted text is printed redacted (§1.11).
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Id = {Id}, Kind = {Kind}, Question = {RedactedPrint.Of(Question)}, Answer = {RedactedPrint.Of(Answer)}, Link = {RedactedPrint.Of(Link)}, ReportCount = {ReportCount}");

        return true;
    }
}
