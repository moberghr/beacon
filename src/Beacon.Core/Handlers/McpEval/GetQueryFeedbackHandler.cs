using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.McpEval;

/// <summary>
/// Every answer a caller rated through feedback, correct or incorrect, newest first: the verdict, an incorrect verdict's
/// reason, the note, the SQL the answer ran and the corrected SQL the rater supplied, the caller who asked and the user who
/// rated it (named as <see cref="UserLabel"/> names users to one another). Read-only: the golden candidates list is where a
/// correct verdict is promoted. An incorrect verdict is otherwise only used silently, by the learning aggregation.
/// </summary>
internal sealed class GetQueryFeedbackHandler(IDbContextFactory<BeaconContext> contextFactory)
    : IRequestHandler<GetQueryFeedbackQuery, PagedList<QueryFeedbackItem>>
{
    public async Task<PagedList<QueryFeedbackItem>> HandleAsync(GetQueryFeedbackQuery request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var query = context.McpQuerySignals
            .Where(x => x.UserVerdict != McpUserVerdict.Unset);

        if (request.ProjectId.HasValue)
        {
            query = query.Where(x => x.ProjectId == request.ProjectId.Value);
        }

        if (request.Verdict.HasValue)
        {
            query = query.Where(x => x.UserVerdict == request.Verdict.Value);
        }

        return await query
            .Select(x =>
                new QueryFeedbackItem
                {
                    SignalId = x.Id,
                    ProjectId = x.ProjectId,
                    ProjectName = context.Projects
                        .Where(y => y.Id == x.ProjectId)
                        .Select(y => y.Name)
                        .FirstOrDefault(),
                    DataSourceId = x.DataSourceId,
                    Tool = x.Tool,
                    Question = x.Question,
                    Verdict = x.UserVerdict,
                    Reason = x.FeedbackReason,
                    Note = x.FeedbackNote,
                    AnswerSql = x.CorrectedSql ?? x.GeneratedSql,
                    CorrectedSql = x.UserCorrectedSql,
                    FromCurator = x.FeedbackFromCurator,
                    Promoted = x.PromotedAt != null,
                    AskedByUserId = x.UserId,
                    AskedByName = context.Users
                        .Where(y => y.Id == x.UserId)
                        .Select(UserLabel.OfUser)
                        .FirstOrDefault(),
                    RatedByUserId = x.FeedbackByUserId,
                    RatedByName = context.Users
                        .Where(y => y.Id == x.FeedbackByUserId)
                        .Select(UserLabel.OfUser)
                        .FirstOrDefault(),
                    CreatedTime = x.CreatedTime
                })
            .ToPagedListAsync(request, cancellationToken, defaultSort: "-createdTime", tiebreaker: nameof(QueryFeedbackItem.SignalId));
    }
}

[ProjectScopeExempt("admin-gated curation (the eval harness)", Policy = ProjectScopeExemptAttribute.AdminPolicy)]
public record GetQueryFeedbackQuery : ListRequest, IRequest<PagedList<QueryFeedbackItem>>
{
    public int? ProjectId { get; init; }

    /// <summary>Only verdicts of this kind; both when unset.</summary>
    public McpUserVerdict? Verdict { get; init; }
}

public record QueryFeedbackItem
{
    public int SignalId { get; init; }

    public int? ProjectId { get; init; }

    public string? ProjectName { get; init; }

    public int? DataSourceId { get; init; }

    /// <summary>The MCP tool the rated answer came from (<c>ask</c>, <c>query</c>, …).</summary>
    public string Tool { get; init; } = "";

    /// <summary>The question asked; empty when the project does not retain query content.</summary>
    public string Question { get; init; } = "";

    public McpUserVerdict Verdict { get; init; }

    /// <summary>Why the answer was rated incorrect; null for a correct verdict or when none was given.</summary>
    public McpFeedbackReason? Reason { get; init; }

    public string? Note { get; init; }

    /// <summary>The SQL the answer ran: the signal's corrected SQL, else its generated SQL; null when not retained.</summary>
    public string? AnswerSql { get; init; }

    /// <summary>The corrected SQL the rater supplied, as stored (checked, without comments); null when none was kept.</summary>
    public string? CorrectedSql { get; init; }

    /// <summary>True when a curator recorded the verdict in an interactive session: the only verdict learning weighs.</summary>
    public bool FromCurator { get; init; }

    /// <summary>True when a golden case was promoted from this answer.</summary>
    public bool Promoted { get; init; }

    /// <summary>The <c>Users.Id</c> of the caller who asked; null when the signal recorded none.</summary>
    public int? AskedByUserId { get; init; }

    public string? AskedByName { get; init; }

    /// <summary>The <c>Users.Id</c> of the user who rated the answer; null for a verdict recorded before Beacon recorded it.</summary>
    public int? RatedByUserId { get; init; }

    public string? RatedByName { get; init; }

    public DateTime CreatedTime { get; init; }
}
