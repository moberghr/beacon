using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class GetQuestionAnswersHandler(IDbContextFactory<BeaconContext> contextFactory, IDocumentAudienceResolver audiences)
    : IRequestHandler<GetQuestionAnswersQuery, PagedList<QuestionAnswerItem>>
{
    public async Task<PagedList<QuestionAnswerItem>> HandleAsync(GetQuestionAnswersQuery request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var page = await ListQuery(context, request.ProjectId, request.Search, audiences.Highest)
            .ToPagedListAsync(request, cancellationToken, defaultSort: "question");

        return page.Map(x => x.ToItem());
    }

    /// <summary>The pairs a call serving <paramref name="audience"/> is served now; <paramref name="search"/> matches question or answer, ignoring case.</summary>
    internal static IQueryable<QuestionAnswerRow> ListQuery(BeaconContext context, int projectId, string? search, DocumentAudienceScope audience)
    {
        var pairs = context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.KnowledgeSource!.Type == KnowledgeSourceType.QuestionAnswers)
            .WhereServed(audience);

        var term = ListRequest.ClampSearch(search)?.ToLowerInvariant();
        if (term != null)
        {
            // The content starts with the question.
            pairs = pairs.Where(x => x.Content.ToLower().Contains(term));
        }

        return pairs
            .Select(x =>
                new QuestionAnswerRow
                {
                    Id = x.Id,
                    Question = x.Title,
                    Content = x.Content,
                    Link = x.SourceUrl,
                    UpdatedTime = x.ImportedTime
                });
    }
}

/// <summary>
/// A project's question-and-answer pairs, a page at a time (20 by default), sorted by question unless the request names a
/// sort. Empty while their knowledge source is disabled: its pairs are stored and not served. Needs Read on the project.
/// </summary>
public record GetQuestionAnswersQuery : ListRequest, IRequest<PagedList<QuestionAnswerItem>>, IProjectAuthorizedRequest, IServesImportedDocuments
{
    public int ProjectId { get; init; }

    public string? Search { get; init; }

    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Read)
    ];
}

/// <summary>One pair; <see cref="UpdatedTime"/> is when it was last saved.</summary>
public sealed record QuestionAnswerItem(int Id, string Question, string Answer, string? Link, DateTime UpdatedTime);

/// <summary>A pair as the list query reads it: the answer still inside the stored content.</summary>
internal sealed class QuestionAnswerRow
{
    public int Id { get; init; }

    public string Question { get; init; } = string.Empty;

    public string Content { get; init; } = string.Empty;

    public string? Link { get; init; }

    public DateTime UpdatedTime { get; init; }

    public QuestionAnswerItem ToItem()
    {
        return new QuestionAnswerItem(Id, Question, QuestionAnswerInput.AnswerOf(Question, Content), Link, UpdatedTime);
    }
}
