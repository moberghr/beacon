using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.KnowledgeSources;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class GetKnowledgeSourcesHandler(IDbContextFactory<BeaconContext> contextFactory)
    : IRequestHandler<GetKnowledgeSourcesQuery, PagedList<KnowledgeSourceItem>>
{
    public async Task<PagedList<KnowledgeSourceItem>> HandleAsync(GetKnowledgeSourcesQuery request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var page = await ListQuery(context, request.ProjectId)
            .ToPagedListAsync(request, cancellationToken, defaultSort: "name");

        return page.Map(x => x.ToItem());
    }

    /// <summary>
    /// A project's live knowledge sources with the number of live documents each imported and the newest sync task of
    /// each (a correlated subquery, no round trip per row). Never selects the stored credentials. The tests check its translation on both providers.
    /// </summary>
    internal static IQueryable<KnowledgeSourceRow> ListQuery(BeaconContext context, int projectId)
    {
        return context.ProjectKnowledgeSources
            .Where(x => x.ProjectId == projectId)
            .Select(x =>
                new KnowledgeSourceRow
                {
                    Id = x.Id,
                    Type = x.Type,
                    Name = x.Name,
                    BaseUrl = x.BaseUrl,
                    WebsiteMode = x.WebsiteMode,
                    SpaceKeys = x.SpaceKeys,
                    LabelFilter = x.LabelFilter,
                    RootPageId = x.RootPageId,
                    PushKey = x.PushKey,
                    ApiKeyIds = x.ApiKeys
                        .OrderBy(y => y.ApiKeyId)
                        .Select(y => y.ApiKeyId)
                        .ToList(),
                    LastSyncedTime = x.LastSyncedTime,
                    LastFullPassTime = x.LastFullPassTime,
                    DisabledTime = x.DisabledTime,
                    Audience = x.Audience,
                    CreatedTime = x.CreatedTime,
                    DocumentCount = context.ProjectImportedDocuments
                        .Where(y => y.KnowledgeSourceId == x.Id)
                        .Count(),
                    LastSync = context.BackgroundTasks
                        .Where(y => y.Kind == BackgroundTaskKind.KnowledgeSourceSync)
                        .Where(y => y.SubjectId == x.Id)
                        .OrderByDescending(y => y.Id)
                        .Select(y =>
                            new LastSyncRow
                            {
                                TaskId = y.Id,
                                State = y.State,
                                RequestedTime = y.CreatedTime,
                                StartedTime = y.StartedTime,
                                FinishedTime = y.FinishedTime,
                                FailureCode = y.FailureCode,
                                WarningCount = y.WarningCount
                            })
                        .FirstOrDefault()
                });
    }
}

/// <summary>
/// A project's knowledge sources, a page at a time (20 by default), sorted by name unless the request names a sort: what
/// each imports (site, space keys, labels, root page), when it last synced and last ran its full pass, whether it is
/// disabled, whom its documents are for, and how many it holds now; for a push source its key and the ids of the API keys that may write to
/// it. The stored credentials, and anything derived from them, are never returned. Needs Read on the project.
/// </summary>
public record GetKnowledgeSourcesQuery(int ProjectId) : ListRequest, IRequest<PagedList<KnowledgeSourceItem>>, IProjectAuthorizedRequest
{
    // [AsParameters] uses this one and then sets every property; through the primary constructor it would bind only
    // ProjectId and ignore the inherited paging. The primary constructor stays: released versions have it.
    public GetKnowledgeSourcesQuery()
        : this(0)
    {
    }

    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Project(ProjectId), ProjectAction.Read)
    ];
}

/// <summary>One knowledge source as the list shows it. <see cref="LabelFilter"/> is empty when the source imports every label.</summary>
public sealed record KnowledgeSourceItem
{
    public required int Id { get; init; }

    public required KnowledgeSourceType Type { get; init; }

    public required string Name { get; init; }

    /// <summary>The Confluence site, or a website's start address or sitemap; null for other types.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>How a website's pages are found: 1 from a start address, 2 from a sitemap; null for other types.</summary>
    public WebsiteReadMode? WebsiteMode { get; init; }

    /// <summary>Empty for other types than Confluence.</summary>
    public required List<string> SpaceKeys { get; init; }

    public required List<string> LabelFilter { get; init; }

    public string? RootPageId { get; init; }

    /// <summary>The key that names a push source in the push API's routes; null for a Confluence source.</summary>
    public string? PushKey { get; init; }

    /// <summary>The ids of the API keys that may write to a push source; empty for a Confluence source.</summary>
    public required List<int> ApiKeyIds { get; init; }

    public DateTime? LastSyncedTime { get; init; }

    public DateTime? LastFullPassTime { get; init; }

    public DateTime? DisabledTime { get; init; }

    /// <summary>Who its documents are for.</summary>
    public required DocumentAudience Audience { get; init; }

    public required DateTime CreatedTime { get; init; }

    public required int DocumentCount { get; init; }

    /// <summary>The id of the newest sync task of this source (manual or nightly); null when it never synced.</summary>
    public int? LastSyncTaskId { get; init; }

    /// <summary>
    /// The state of that task as the status route names it, as a number: 0 queued, 1 running, 2 succeeded, 3 failed,
    /// 4 skipped. Null when it never synced. A task its job runner stopped running shows its stored state until the next
    /// start or status read gives it up as abandoned.
    /// </summary>
    public BackgroundTaskState? LastSyncState { get; init; }

    /// <summary>When that task was queued.</summary>
    public DateTime? LastSyncRequestedTime { get; init; }

    /// <summary>When that task started running; null while it is queued or when it never ran.</summary>
    public DateTime? LastSyncStartedTime { get; init; }

    /// <summary>When that task finished; null while it is queued or running.</summary>
    public DateTime? LastSyncFinishedTime { get; init; }

    /// <summary>Why that task failed or was skipped, as a <see cref="BackgroundTasks.BackgroundTaskFailureCodes"/> code or a sync result code; never a message.</summary>
    public string? LastSyncFailureCode { get; init; }

    /// <summary>How many pages that sync left out or warned about; null when its task reports none.</summary>
    public int? LastSyncWarningCount { get; init; }
}

/// <summary>The newest sync task of a source as the list query reads it: codes, states, times and counts only.</summary>
internal sealed class LastSyncRow
{
    public int TaskId { get; init; }

    public BackgroundTaskState State { get; init; }

    public DateTime RequestedTime { get; init; }

    public DateTime? StartedTime { get; init; }

    public DateTime? FinishedTime { get; init; }

    public string? FailureCode { get; init; }

    public int? WarningCount { get; init; }
}

/// <summary>A knowledge source as the list query reads it: the stored scope still comma-separated, so the page can be sorted in SQL.</summary>
internal sealed class KnowledgeSourceRow
{
    public int Id { get; init; }

    public KnowledgeSourceType Type { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? BaseUrl { get; init; }

    public WebsiteReadMode? WebsiteMode { get; init; }

    public string? SpaceKeys { get; init; }

    public string? LabelFilter { get; init; }

    public string? RootPageId { get; init; }

    public string? PushKey { get; init; }

    public List<int> ApiKeyIds { get; init; } = [];

    public DateTime? LastSyncedTime { get; init; }

    public DateTime? LastFullPassTime { get; init; }

    public DateTime? DisabledTime { get; init; }

    public DocumentAudience Audience { get; init; }

    public DateTime CreatedTime { get; init; }

    public int DocumentCount { get; init; }

    public LastSyncRow? LastSync { get; init; }

    public KnowledgeSourceItem ToItem()
    {
        var scope = ConfluenceScope.FromStored(SpaceKeys, LabelFilter, RootPageId);

        return new KnowledgeSourceItem
        {
            Id = Id,
            Type = Type,
            Name = Name,
            BaseUrl = BaseUrl,
            WebsiteMode = WebsiteMode,
            SpaceKeys = scope.SpaceKeys.ToList(),
            LabelFilter = scope.Labels.ToList(),
            RootPageId = scope.RootPageId,
            PushKey = PushKey,
            ApiKeyIds = ApiKeyIds,
            LastSyncedTime = LastSyncedTime,
            LastFullPassTime = LastFullPassTime,
            DisabledTime = DisabledTime,
            Audience = Audience,
            CreatedTime = CreatedTime,
            DocumentCount = DocumentCount,
            LastSyncTaskId = LastSync?.TaskId,
            LastSyncState = LastSync?.State,
            LastSyncRequestedTime = LastSync?.RequestedTime,
            LastSyncStartedTime = LastSync?.StartedTime,
            LastSyncFinishedTime = LastSync?.FinishedTime,
            LastSyncFailureCode = LastSync?.FailureCode,
            LastSyncWarningCount = LastSync?.WarningCount
        };
    }
}
