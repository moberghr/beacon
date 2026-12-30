using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Beacon.Core.KnowledgeSources.Websites;

/// <summary>
/// One sync of a website source: its public pages become the project's imported documents (source key
/// <c>website:{sourceId}</c>, path = host, path and query of the page). A website tells no changes, so every sync is a full
/// pass. Answers without any outbound call, with a code saying why, while <c>Beacon:KnowledgeSources:Website:Enabled</c> is
/// off or when the source is missing, archived or disabled; a failed first request or write throws and moves no cursor. Runs
/// as whoever the scope runs as; the caller checks access first (<see cref="KnowledgeSourceSyncTaskExecutor"/>).
/// </summary>
internal interface IWebsiteSyncService
{
    Task<KnowledgeSourceSyncResult> SyncAsync(int knowledgeSourceId, CancellationToken cancellationToken);
}

/// <summary>
/// Reads the site (<see cref="IWebsiteReader"/>) and writes what it read as a partial set. What it archives:
/// <list type="bullet">
/// <item>always, the documents of pages the source's address no longer covers (it was changed);</item>
/// <item>the documents of pages that are gone, ask for a sign-in, ask not to be indexed or are kept from Beacon by
/// robots.txt, and, only when every page of the site is known, of those the site no longer lists.</item>
/// </list>
/// The second kind is archived only when it does not look wrong: a site that gives no page while documents are stored
/// (<see cref="KnowledgeSourceSyncCodes.PageListingEmpty"/>), or one that would lose more than half of more than
/// <see cref="KnowledgeSourceSyncService.SuspectListingFloor"/> stored documents
/// (<see cref="KnowledgeSourceSyncCodes.PageListingShrunk"/>), loses none of them. The pages that were read are written
/// either way, so a site that moved its pages is accepted once the new ones are stored too. A page that could not be read
/// keeps its document, as does one that gives no text this time. Logs ids, counts and codes only, never an address, title or text (§1.11).
/// </summary>
internal sealed class WebsiteSyncService(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeSourceHostPolicy hostPolicy,
    IWebsiteReader reader,
    IImportedDocumentWriter writer,
    IOptions<KnowledgeSourceOptions> options,
    TimeProvider timeProvider,
    ILogger<WebsiteSyncService> logger) : IWebsiteSyncService
{
    public async Task<KnowledgeSourceSyncResult> SyncAsync(int knowledgeSourceId, CancellationToken cancellationToken)
    {
        if (!options.Value.Website.Enabled)
        {
            return new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.FeatureOff);
        }

        var source = await LoadAsync(knowledgeSourceId, cancellationToken);
        if (source == null)
        {
            return new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.NotFound);
        }

        if (source.ArchivedTime != null)
        {
            return new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.Archived);
        }

        if (source.DisabledTime != null)
        {
            return new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.Disabled);
        }

        var startedTime = timeProvider.GetUtcNow().UtcDateTime;
        var sourceKey = KnowledgeSourceKeys.Of(KnowledgeSourceType.Website, source.Id);
        var stage = "site";
        try
        {
            // The allowed hosts may have changed since the address was saved.
            var scope = new WebsiteScope(hostPolicy.EnsureWebsiteAllowed(source.BaseUrl), source.WebsiteMode ?? WebsiteReadMode.StartUrl);
            var stored = await StoredAsync(source.ProjectId, sourceKey, cancellationToken);
            stage = "pages";
            var read = await reader.ReadAsync(
                scope,
                stored
                    .Select(x => x.Path)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase),
                cancellationToken);

            var readPaths = read.Pages
                .Select(x => x.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var outside = stored
                .Where(x => !readPaths.Contains(x.Path))
                .Where(x => !Uri.TryCreate(x.SourceUrl, UriKind.Absolute, out var address) || !scope.Covers(address))
                .Select(x => x.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var inside = stored
                .Select(x => x.Path)
                .Where(x => !outside.Contains(x))
                .ToList();
            var disappeared = inside
                .Where(x => !readPaths.Contains(x))
                .Where(x => read.Left.Contains(x) || (read.IsListingComplete && !read.Listed.Contains(x)))
                .ToList();
            var suspect = SuspectReason(read, inside.Count, disappeared.Count);

            stage = "write";
            var written = await writer.WriteAsync(
                source.ProjectId,
                [
                    new ImportedDocumentSet(sourceKey, DocumentsOf(source.Id, read.Pages), ImportedDocumentRemoval.PartialSet)
                    {
                        RemovePaths = suspect == null ? [.. outside, .. disappeared] : outside,
                        LeaveOutOver = ImportedDocumentChunkBudget.Synced
                    }
                ],
                cancellationToken);
            if (written.KnowledgeSourceGone)
            {
                logger.LogInformation("Knowledge source {KnowledgeSourceId} was removed during its sync; nothing was written.", source.Id);

                return new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.Archived);
            }

            stage = "cursor";
            var fullPass = FullPassOf(read, suspect);
            var isSaved = await SaveCursorAsync(source, startedTime, fullPass == KnowledgeSourceFullPass.Complete, cancellationToken);
            var result = new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.Synced)
            {
                Added = written.Added,
                Updated = written.Updated,
                Unchanged = written.Unchanged,
                Removed = written.Removed,
                RestrictedPages = read.Restricted,
                ExcludedByRobotsPages = read.Excluded,
                UnverifiedPages = read.Unverified,
                OversizedPages = read.Oversized,
                OverChunkLimitPages = written.LeftOutForChunks,
                ListingComplete = read.Stop == WebsiteListingStop.Complete,
                WebsiteStop = read.Stop,
                FullPass = fullPass,
                FullPassReason = suspect ?? (read.IsListingComplete ? null : WebsiteListingStops.CodeOf(read.Stop)),
                CursorMoved = isSaved,
                CursorCode = isSaved ? null : KnowledgeSourceSyncCodes.CursorConflict,
                ReindexFailed = written.ReindexFailed
            };
            LogSynced(source, result);

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                "Knowledge source {KnowledgeSourceId} sync failed at {Stage}; its cursor did not move ({Failure}).",
                source.Id,
                stage,
                FailureCodes.Describe(ex));
            throw;
        }
    }

    private static string? SuspectReason(WebsiteReadResult read, int stored, int disappeared)
    {
        if (disappeared == 0)
        {
            return null;
        }

        if (read.Pages.Count == 0)
        {
            return KnowledgeSourceSyncCodes.PageListingEmpty;
        }

        return stored > KnowledgeSourceSyncService.SuspectListingFloor && disappeared * 2 > stored
            ? KnowledgeSourceSyncCodes.PageListingShrunk
            : null;
    }

    private static KnowledgeSourceFullPass FullPassOf(WebsiteReadResult read, string? suspect)
    {
        if (suspect != null)
        {
            return KnowledgeSourceFullPass.Suspect;
        }

        return read.IsListingComplete ? KnowledgeSourceFullPass.Complete : KnowledgeSourceFullPass.Incomplete;
    }

    // No front matter: its keys would pass for a Confluence page's place in the embedded text.
    private static List<ImportedDocumentInput> DocumentsOf(int knowledgeSourceId, IReadOnlyList<WebsitePage> pages)
    {
        return pages
            .Select(x =>
                new ImportedDocumentInput(x.Path, x.Title, x.Markdown, null)
                {
                    KnowledgeSourceId = knowledgeSourceId,
                    SourceUrl = x.Address.AbsoluteUri,
                    SourceModifiedTime = x.LastModifiedUtc
                })
            .ToList();
    }

    private async Task<SourceState?> LoadAsync(int knowledgeSourceId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectKnowledgeSources
            .IgnoreQueryFilters()
            .Where(x => x.Id == knowledgeSourceId)
            .Where(x => x.Type == KnowledgeSourceType.Website)
            .Select(x =>
                new SourceState(
                    x.Id,
                    x.ProjectId,
                    x.BaseUrl!,
                    x.WebsiteMode,
                    x.LastSyncedTime,
                    x.LastFullPassTime,
                    x.DisabledTime,
                    x.ArchivedTime))
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<List<StoredPage>> StoredAsync(int projectId, string sourceKey, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.SourceKey == sourceKey)
            .Select(x => new StoredPage(x.Path, x.SourceUrl))
            .ToListAsync(cancellationToken);
    }

    // One conditional update after the documents were saved: only while the source is live and enabled, reads what this sync
    // read, and no other sync wrote its times meanwhile.
    private async Task<bool> SaveCursorAsync(SourceState source, DateTime startedTime, bool isFullPass, CancellationToken cancellationToken)
    {
        var fullPassTime = isFullPass ? startedTime : source.LastFullPassTime;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var updated = await context.ProjectKnowledgeSources
            .Where(x => x.Id == source.Id)
            .Where(x => x.DisabledTime == null)
            .Where(x => x.BaseUrl == source.BaseUrl)
            .Where(x => x.WebsiteMode == source.WebsiteMode)
            .Where(x => x.LastSyncedTime == source.LastSyncedTime)
            .Where(x => x.LastFullPassTime == source.LastFullPassTime)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.LastSyncedTime, startedTime)
                    .SetProperty(y => y.LastFullPassTime, fullPassTime),
                cancellationToken);
        if (updated == 0)
        {
            logger.LogWarning(
                "Knowledge source {KnowledgeSourceId}: the cursor was not moved ({CursorCode}); the source was archived, disabled or its address changed, or another sync moved it meanwhile.",
                source.Id,
                KnowledgeSourceSyncCodes.CursorConflict);
        }

        return updated == 1;
    }

    private void LogSynced(SourceState source, KnowledgeSourceSyncResult result)
    {
        var isAbnormal = result.WebsiteStop is not (WebsiteListingStop.Complete or WebsiteListingStop.BudgetReached or WebsiteListingStop.TimeBudgetReached)
            || result.FullPass == KnowledgeSourceFullPass.Suspect
            || result.CursorCode != null
            || result.UnverifiedPages > 0
            || result.OversizedPages > 0
            || result.OverChunkLimitPages > 0;
        logger.Log(
            isAbnormal ? LogLevel.Warning : LogLevel.Information,
            "Knowledge source {KnowledgeSourceId} synced into project {ProjectId} ({Result}): {Added} added, {Updated} updated, {Unchanged} unchanged, {Removed} archived, {Restricted} restricted, {Excluded} excluded by robots.txt, {Unverified} unverified, {Oversized} oversized, {OverChunkLimit} over the chunk limit; listing {ListingStop}, full pass {FullPass} ({FullPassReason}), cursor moved {CursorMoved} ({CursorCode}).",
            source.Id,
            source.ProjectId,
            result.ResultCode,
            result.Added,
            result.Updated,
            result.Unchanged,
            result.Removed,
            result.RestrictedPages,
            result.ExcludedByRobotsPages,
            result.UnverifiedPages,
            result.OversizedPages,
            result.OverChunkLimitPages,
            result.ListingStopCode,
            KnowledgeSourceFullPasses.CodeOf(result.FullPass),
            result.FullPassReason,
            result.CursorMoved,
            result.CursorCode);
    }

    private sealed record StoredPage(string Path, string? SourceUrl)
    {
        public override string ToString() => nameof(StoredPage);
    }

    private sealed record SourceState(
        int Id,
        int ProjectId,
        string BaseUrl,
        WebsiteReadMode? WebsiteMode,
        DateTime? LastSyncedTime,
        DateTime? LastFullPassTime,
        DateTime? DisabledTime,
        DateTime? ArchivedTime)
    {
        // Never prints the address.
        public override string ToString() => $"SourceState {{ Id = {Id}, ProjectId = {ProjectId} }}";
    }
}
