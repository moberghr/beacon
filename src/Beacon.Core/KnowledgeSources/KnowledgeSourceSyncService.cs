using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources.Websites;
using Beacon.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Beacon.Core.KnowledgeSources;

/// <summary>
/// One sync of a knowledge source: the pages of its scope changed since its last successful sync become the project's
/// imported documents (<see cref="ProjectImportedDocument"/>, source key <c>confluence:{sourceId}</c>, path = page id), and
/// once a day a full pass archives the documents whose page is gone or restricted and imports the listed pages that have no
/// document. Runs as whoever the scope runs as; the caller checks access first (<see cref="KnowledgeSourceSyncTaskExecutor"/>).
/// </summary>
internal interface IKnowledgeSourceSyncService
{
    /// <summary>
    /// Syncs source <paramref name="knowledgeSourceId"/>. Answers without any outbound call, with a code saying why, while
    /// <c>Beacon:KnowledgeSources:Enabled</c> is off or when the source is missing, archived, disabled or its stored
    /// credentials cannot be read. A failed listing or write throws and moves no cursor.
    /// </summary>
    Task<KnowledgeSourceSyncResult> SyncAsync(int knowledgeSourceId, CancellationToken cancellationToken);
}

/// <summary>Why a sync ran or did not (<see cref="KnowledgeSourceSyncResult.Code"/>): codes, never a value.</summary>
internal static class KnowledgeSourceSyncCodes
{
    public const string Synced = "synced";

    /// <summary>
    /// A sync that ran but did not finish everything (<see cref="KnowledgeSourceSyncResult.IsPartial"/>): the result code
    /// its security event carries; the task succeeds with a warning count of at least one.
    /// </summary>
    public const string SyncedPartial = "synced_partial";

    /// <summary>
    /// The changed-pages listing stopped early and the cursor could not move past what it read, so the next sync would read
    /// the same pages again: the task fails with this code (raise <c>MaxPagesPerSync</c>).
    /// </summary>
    public const string ListingStalled = "listing_stalled";

    /// <summary>The sync ran past the task's own time limit and was stopped (not the caller's cancellation).</summary>
    public const string SyncTimeout = "sync_timeout";

    /// <summary>
    /// The cursor was not written: between the read and the write the source was archived, disabled, its site or scope
    /// changed, or another sync moved its cursor.
    /// </summary>
    public const string CursorConflict = "cursor_conflict";

    /// <summary>A full pass whose complete page listing was empty while documents are stored: nothing archived.</summary>
    public const string PageListingEmpty = "page_listing_empty";

    /// <summary>
    /// A full pass whose complete page listing would archive more than half of the stored documents (more than
    /// <see cref="KnowledgeSourceSyncService.SuspectListingFloor"/> stored): nothing archived.
    /// </summary>
    public const string PageListingShrunk = "page_listing_shrunk";

    /// <summary>A full pass that left pages to import for the next sync: the page budget was spent.</summary>
    public const string ReimportBudgetReached = "reimport_budget_reached";

    /// <summary>A full pass whose read of the pages to import stopped early (the log names why).</summary>
    public const string ReimportStopped = "reimport_stopped";

    /// <summary>The deployment lock of the source's type (<c>Beacon:KnowledgeSources:Enabled</c>, <c>:Website:Enabled</c>) is off.</summary>
    public const string FeatureOff = "knowledge_sources_off";

    public const string NotFound = "not_found";

    public const string Archived = "knowledge_source_archived";

    public const string Disabled = "knowledge_source_disabled";

    /// <summary>The stored credentials could not be decrypted or are not the expected JSON.</summary>
    public const string CredentialsUnreadable = "credentials_unreadable";
}

/// <summary>
/// Whether a sync ran the daily full pass and how it went. <see cref="Incomplete"/>: its page listing stopped early
/// (nothing archived), or it was complete and archived but left pages to import (the reason code says which); either way
/// the full-pass time stays and the next sync runs it again. <see cref="Suspect"/>: its complete listing was empty or would
/// archive more than half of the stored documents, so it archived and imported nothing.
/// </summary>
internal enum KnowledgeSourceFullPass
{
    NotDue = 0,
    Complete = 1,
    Incomplete = 2,
    Suspect = 3
}

/// <summary>The stable codes of <see cref="KnowledgeSourceFullPass"/>, for security events.</summary>
internal static class KnowledgeSourceFullPasses
{
    public static string CodeOf(KnowledgeSourceFullPass fullPass) => fullPass switch
    {
        KnowledgeSourceFullPass.NotDue => "not_due",
        KnowledgeSourceFullPass.Complete => "complete",
        KnowledgeSourceFullPass.Incomplete => "incomplete",
        _ => "suspect",
    };
}

/// <summary>
/// What a sync did: its code and, for <see cref="KnowledgeSourceSyncCodes.Synced"/> (or
/// <see cref="KnowledgeSourceSyncCodes.ListingStalled"/>), the documents the write added, rewrote, left alone and archived,
/// the pages left out or removed because of a read restriction in this run (<see cref="RestrictedPages"/>), the pages it
/// could not verify (<see cref="UnverifiedPages"/>: not imported, a stored document kept), the pages too large to read
/// (<see cref="OversizedPages"/>), the pages kept as plain text, the pages the full pass imported because they had no
/// document, why the changed-pages listing stopped (when not complete, the next sync continues where this one stopped), how
/// the full pass went and why, and whether the cursor moved (and, when it should have and did not, why).
/// </summary>
internal sealed record KnowledgeSourceSyncResult(string Code)
{
    public int Added { get; init; }

    public int Updated { get; init; }

    public int Unchanged { get; init; }

    public int Removed { get; init; }

    /// <summary>
    /// The restricted pages this run left out (read in the changed listing or by the full pass to import) or whose stored
    /// document the full pass archived for a restriction; the same meaning on every run.
    /// </summary>
    public int RestrictedPages { get; init; }

    /// <summary>The pages whose restriction this run could not tell (and that no listing found restricted).</summary>
    public int UnverifiedPages { get; init; }

    /// <summary>The pages of a website its robots.txt keeps Beacon from: not requested, a stored document archived.</summary>
    public int ExcludedByRobotsPages { get; init; }

    /// <summary>The pages left out because even alone their answer exceeded the client's response size cap.</summary>
    public int OversizedPages { get; init; }

    public int PlainTextPages { get; init; }

    /// <summary>
    /// The new or changed pages left out because their search chunks would be too many or too large together
    /// (<see cref="HostDocs.ImportedDocumentChunkBudget.Synced"/>); a document stored for such a page is kept as it was.
    /// </summary>
    public int OverChunkLimitPages { get; init; }

    /// <summary>The pages the full pass imported because they were listed and had no live document.</summary>
    public int ReimportedPages { get; init; }

    public bool ListingComplete { get; init; }

    public ConfluenceListingStop ListingStop { get; init; }

    /// <summary>Why the read of a website stopped; null for a Confluence sync.</summary>
    public WebsiteListingStop? WebsiteStop { get; init; }

    /// <summary>The stable code of why the listing stopped, whatever the source's type.</summary>
    public string ListingStopCode => WebsiteStop is { } stop ? WebsiteListingStops.CodeOf(stop) : ConfluenceListingStops.CodeOf(ListingStop);

    public KnowledgeSourceFullPass FullPass { get; init; }

    /// <summary>
    /// Why the full pass is <see cref="KnowledgeSourceFullPass.Incomplete"/> or <see cref="KnowledgeSourceFullPass.Suspect"/>:
    /// the page listing's stop code (<see cref="ConfluenceListingStops"/>) or one of
    /// <see cref="KnowledgeSourceSyncCodes.PageListingEmpty"/>, <see cref="KnowledgeSourceSyncCodes.PageListingShrunk"/>,
    /// <see cref="KnowledgeSourceSyncCodes.ReimportBudgetReached"/>, <see cref="KnowledgeSourceSyncCodes.ReimportStopped"/>.
    /// </summary>
    public string? FullPassReason { get; init; }

    /// <summary>Why the full pass's read of the pages to import stopped, when it ran.</summary>
    public ConfluenceListingStop? ReimportStop { get; init; }

    public bool CursorMoved { get; init; }

    /// <summary><see cref="KnowledgeSourceSyncCodes.CursorConflict"/> when the cursor should have moved and was not written.</summary>
    public string? CursorCode { get; init; }

    /// <summary>
    /// The embedding re-index after the write did not complete (<see cref="HostDocs.ImportedDocumentWriteResult.ReindexFailed"/>):
    /// the documents are saved and keyword-searchable, and the recurring re-index embeds them.
    /// </summary>
    public bool ReindexFailed { get; init; }

    public bool IsSynced => Code == KnowledgeSourceSyncCodes.Synced;

    /// <summary>
    /// A sync that did not finish everything: a listing or full pass that stopped early or looked wrong, a cursor not
    /// written, pages it could not verify or read, or pages kept as plain text.
    /// </summary>
    public bool IsPartial => !ListingComplete
        || FullPass is KnowledgeSourceFullPass.Incomplete or KnowledgeSourceFullPass.Suspect
        || CursorCode != null
        || UnverifiedPages > 0
        || OversizedPages > 0
        || OverChunkLimitPages > 0
        || PlainTextPages > 0;

    /// <summary>The code a sync's security event carries: <see cref="KnowledgeSourceSyncCodes.SyncedPartial"/> for a partial one.</summary>
    public string ResultCode => IsSynced && IsPartial ? KnowledgeSourceSyncCodes.SyncedPartial : Code;

    /// <summary>
    /// What the task reports: the pages left out or warned about (restricted, unverified, oversized, plain text) plus one
    /// for each part of the run that did not finish (the changed listing, the full pass, the cursor), so a partial run
    /// always has at least one.
    /// </summary>
    public int WarningCount => RestrictedPages
        + UnverifiedPages
        + OversizedPages
        + OverChunkLimitPages
        + PlainTextPages
        + (ListingComplete ? 0 : 1)
        + (FullPass is KnowledgeSourceFullPass.Incomplete or KnowledgeSourceFullPass.Suspect ? 1 : 0)
        + (CursorCode == null ? 0 : 1);
}

/// <summary>
/// The stored form of a Confluence knowledge source's credentials, encrypted with <see cref="IEncryptionService"/> into
/// <see cref="ProjectKnowledgeSource.EncryptedCredentials"/>: <c>{"email":"…","apiToken":"…"}</c>.
/// </summary>
internal static class KnowledgeSourceCredentialsJson
{
    /// <summary>The JSON to encrypt and store for <paramref name="credentials"/>.</summary>
    public static string Write(ConfluenceCredentials credentials)
    {
        return JsonSerializer.Serialize(new StoredCredentials { Email = credentials.Email, ApiToken = credentials.ApiToken });
    }

    /// <summary>The credentials a decrypted value holds; null when it is not that JSON or misses either value.</summary>
    public static ConfluenceCredentials? Read(string json)
    {
        var stored = JsonSerializer.Deserialize<StoredCredentials>(json);

        return string.IsNullOrWhiteSpace(stored?.Email) || string.IsNullOrWhiteSpace(stored.ApiToken)
            ? null
            : new ConfluenceCredentials(stored.Email, stored.ApiToken);
    }

    private sealed class StoredCredentials
    {
        [JsonPropertyName("email")]
        public string? Email { get; init; }

        [JsonPropertyName("apiToken")]
        public string? ApiToken { get; init; }
    }
}

/// <summary>
/// The frontmatter a synced Confluence page is stored with (<see cref="ProjectImportedDocument.FrontmatterJson"/>), which
/// retrieval reads for the chunk prefix: <c>{"spaceKey":"ENG","breadcrumb":["Home","Payments"],"labels":["loans"]}</c> —
/// the space key, the ancestor titles from the space root down to the parent, and the labels in ordinal order (so a
/// reordering alone does not rewrite the document).
/// </summary>
internal static class KnowledgeSourceFrontmatter
{
    internal const string SpaceKeyProperty = "spaceKey";

    internal const string BreadcrumbProperty = "breadcrumb";

    internal const string LabelsProperty = "labels";

    public static string ToJson(ConfluencePage page)
    {
        var labels = page.Labels
            .Order(StringComparer.Ordinal)
            .ToList();

        return JsonSerializer.Serialize(new Frontmatter(page.SpaceKey, page.AncestorTitles, labels));
    }

    private sealed record Frontmatter(
        [property: JsonPropertyName(SpaceKeyProperty)] string SpaceKey,
        [property: JsonPropertyName(BreadcrumbProperty)] IReadOnlyList<string> Breadcrumb,
        [property: JsonPropertyName(LabelsProperty)] IReadOnlyList<string> Labels);
}

/// <summary>
/// Reads the changed pages (window from <see cref="ProjectKnowledgeSource.LastSyncedTime"/>, all pages when null), converts
/// each readable page's storage body to Markdown and writes them through <see cref="IImportedDocumentWriter"/> as a partial
/// set; a restricted page (its own or an ancestor's read restriction) is never imported, is counted, and its stored document
/// is archived; a page whose restriction could not be told (<see cref="ConfluencePageAccess.Unverified"/>) is not imported
/// in this run, is counted, and its stored document is kept. When <see cref="ProjectKnowledgeSource.LastFullPassTime"/> is
/// unset or <see cref="FullPassInterval"/> old, it also lists every page id of the scope (one restriction cache for both
/// listings). Only a complete listing that does not look wrong archives: the stored documents whose page it does not hold
/// or holds restricted (a page it no longer holds is not imported even when the changed listing still had it), and it
/// imports the readable pages it holds that have no live document, within what is left of <c>MaxPagesPerSync</c>. An
/// incomplete listing archives nothing; an empty one while documents are stored, or one that would archive more than half
/// of more than <see cref="SuspectListingFloor"/> stored documents, archives and imports nothing (suspect). Either way, and
/// when pages were left to import, the full-pass time stays, so the next sync runs it again.
/// <para>
/// The documents are one unit of work (the writer's single save). The cursor is written after it, as one conditional
/// update of the source row (still live and enabled, its site and scope and its cursors as this sync read them), so a
/// failed listing or write never moves it, a sync that overlapped another never moves it past what the other wrote, and a
/// sync whose scope changed meanwhile never writes a cursor for the new scope. It moves to the time this sync started when
/// the changed listing was complete, else to the newest listed page's modified time (the listing is oldest change first,
/// so the next sync continues from there), never backwards; an incomplete listing that cannot move it answers
/// <see cref="KnowledgeSourceSyncCodes.ListingStalled"/>. The full-pass time moves to the start time only after a complete
/// full pass. Logs ids, counts and codes only, never a title, URL, label or content (§1.11).
/// </para>
/// </summary>
internal sealed class KnowledgeSourceSyncService(
    IDbContextFactory<BeaconContext> contextFactory,
    IConfluenceClient client,
    IImportedDocumentWriter writer,
    IEncryptionService encryption,
    IOptions<KnowledgeSourceOptions> options,
    TimeProvider timeProvider,
    ILogger<KnowledgeSourceSyncService> logger) : IKnowledgeSourceSyncService
{
    /// <summary>
    /// How long after a complete full pass the next sync lists every page again: a day, less an hour of slack so the
    /// nightly sync (which starts at about the same time each night, a few seconds earlier or later) always runs it, and a
    /// page restricted or deleted on the site stops being served after the next nightly run.
    /// </summary>
    internal static readonly TimeSpan FullPassInterval = TimeSpan.FromHours(23);

    /// <summary>
    /// With more stored documents than this, a complete full-pass listing that would archive more than half of them is
    /// taken for a wrong answer and archives nothing.
    /// </summary>
    internal const int SuspectListingFloor = 10;

    /// <summary>The source key of a Confluence source's imported documents.</summary>
    internal static string SourceKeyOf(int knowledgeSourceId) =>
        KnowledgeSourceKeys.Of(KnowledgeSourceType.Confluence, knowledgeSourceId);

    public async Task<KnowledgeSourceSyncResult> SyncAsync(int knowledgeSourceId, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.FeatureOff);
        }

        SourceState? source;
        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            source = await context.ProjectKnowledgeSources
                .IgnoreQueryFilters()
                .Where(x => x.Id == knowledgeSourceId)
                .Where(x => x.Type == KnowledgeSourceType.Confluence)
                .Select(x =>
                    new SourceState(
                        x.Id,
                        x.ProjectId,
                        x.BaseUrl!,
                        x.SpaceKeys!,
                        x.LabelFilter,
                        x.RootPageId,
                        x.EncryptedCredentials!,
                        x.LastSyncedTime,
                        x.LastFullPassTime,
                        x.DisabledTime,
                        x.ArchivedTime))
                .FirstOrDefaultAsync(cancellationToken);
        }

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

        var credentials = ReadCredentials(source);
        if (credentials == null)
        {
            return new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.CredentialsUnreadable);
        }

        var startedTime = timeProvider.GetUtcNow().UtcDateTime;
        var scope = ConfluenceScope.FromStored(source.SpaceKeys, source.LabelFilter, source.RootPageId);
        var sourceKey = SourceKeyOf(source.Id);
        var restrictions = new ConfluenceRestrictionCache();
        var stage = "changed_pages";
        try
        {
            var changed = await client.GetChangedPagesAsync(source.BaseUrl, credentials, scope, source.LastSyncedTime, restrictions, cancellationToken);
            var restricted = IdsOf(changed.Pages, ConfluencePageAccess.Restricted);
            var unverified = IdsOf(changed.Pages, ConfluencePageAccess.Unverified);
            var removePaths = new HashSet<string>(restricted, StringComparer.Ordinal);
            var candidates = changed.Pages.ToList();
            var changedIds = changed.Pages
                .Select(x => x.Id)
                .ToHashSet(StringComparer.Ordinal);
            var oversized = changed.OversizedPages;

            // A trusted full pass is read after the changed pages, so it is the newer word: a changed page it does not hold
            // as readable (deleted, moved out of the scope, restricted or unverified meanwhile) is not imported either.
            HashSet<string>? readableListed = null;
            var fullPass = KnowledgeSourceFullPass.NotDue;
            string? fullPassReason = null;
            ConfluenceListingStop? reimportStop = null;
            if (source.LastFullPassTime == null || startedTime - source.LastFullPassTime.Value >= FullPassInterval)
            {
                stage = "page_ids";
                var listing = await client.GetPageIdsAsync(source.BaseUrl, credentials, scope, restrictions, cancellationToken);
                if (!listing.IsComplete)
                {
                    fullPass = KnowledgeSourceFullPass.Incomplete;
                    fullPassReason = ConfluenceListingStops.CodeOf(listing.Stop);
                }
                else
                {
                    var stored = (await StoredPathsAsync(source.ProjectId, sourceKey, cancellationToken))
                        .ToHashSet(StringComparer.Ordinal);
                    var listedIds = listing.Pages
                        .Where(x => x.Access != ConfluencePageAccess.Restricted)
                        .Select(x => x.Id)
                        .ToHashSet(StringComparer.Ordinal);
                    var listingRestricted = RefIdsOf(listing.Pages, ConfluencePageAccess.Restricted);
                    var archived = stored
                        .Where(x => listingRestricted.Contains(x) || !listedIds.Contains(x))
                        .ToList();
                    fullPassReason = SuspectReason(listing.Pages.Count, stored.Count, archived.Count);
                    fullPass = fullPassReason == null ? KnowledgeSourceFullPass.Complete : KnowledgeSourceFullPass.Suspect;
                    if (fullPass == KnowledgeSourceFullPass.Complete)
                    {
                        readableListed = RefIdsOf(listing.Pages, ConfluencePageAccess.Readable);
                        unverified.UnionWith(RefIdsOf(listing.Pages, ConfluencePageAccess.Unverified));
                        removePaths.UnionWith(archived);
                        restricted.UnionWith(listingRestricted
                            .Where(x => stored.Contains(x) || changedIds.Contains(x)));

                        // The readable listed pages without a live document (archived earlier, or never imported because an
                        // earlier listing stopped): imported now, within what is left of the page budget.
                        var missing = listing.Pages
                            .Where(x => x.Access == ConfluencePageAccess.Readable)
                            .Where(x => !stored.Contains(x.Id))
                            .Where(x => !changedIds.Contains(x.Id))
                            .Select(x => x.Id)
                            .ToList();
                        var room = Math.Max(0, options.Value.MaxPagesPerSync - changed.Pages.Count - changed.OversizedPages);
                        var batch = missing
                            .Take(room)
                            .ToList();
                        if (batch.Count > 0)
                        {
                            stage = "missing_pages";
                            var fetched = await client.GetPagesByIdAsync(source.BaseUrl, credentials, scope, batch, restrictions, cancellationToken);
                            candidates.AddRange(fetched.Pages);
                            restricted.UnionWith(IdsOf(fetched.Pages, ConfluencePageAccess.Restricted));
                            unverified.UnionWith(IdsOf(fetched.Pages, ConfluencePageAccess.Unverified));
                            oversized += fetched.OversizedPages;
                            reimportStop = fetched.Stop;
                        }

                        if (reimportStop is { } stop && stop != ConfluenceListingStop.Complete)
                        {
                            fullPass = KnowledgeSourceFullPass.Incomplete;
                            fullPassReason = KnowledgeSourceSyncCodes.ReimportStopped;
                        }
                        else if (batch.Count < missing.Count)
                        {
                            fullPass = KnowledgeSourceFullPass.Incomplete;
                            fullPassReason = KnowledgeSourceSyncCodes.ReimportBudgetReached;
                        }
                    }
                }
            }

            var plainText = 0;
            var reimported = 0;
            var imported = new HashSet<string>(StringComparer.Ordinal);
            var documents = new List<ImportedDocumentInput>();
            foreach (var page in candidates)
            {
                if (!page.IsReadable
                    || (readableListed != null && !readableListed.Contains(page.Id))
                    || !imported.Add(page.Id))
                {
                    continue;
                }

                if (!changedIds.Contains(page.Id))
                {
                    reimported++;
                }

                var markdown = ConfluenceStorageConverter.Convert(page.StorageBody);
                if (markdown.IsPlainTextFallback)
                {
                    plainText++;
                }

                documents.Add(new ImportedDocumentInput(page.Id, page.Title, markdown.Text, KnowledgeSourceFrontmatter.ToJson(page))
                {
                    KnowledgeSourceId = source.Id,
                    SourceUrl = SourceUrlOf(page),
                    SourceVersion = page.Version.ToString(CultureInfo.InvariantCulture),
                    SourceModifiedTime = page.LastModifiedUtc
                });
            }

            stage = "write";
            var written = await writer.WriteAsync(
                source.ProjectId,
                [
                    new ImportedDocumentSet(sourceKey, documents, ImportedDocumentRemoval.PartialSet)
                    {
                        RemovePaths = removePaths,
                        LeaveOutOver = ImportedDocumentChunkBudget.Synced
                    }
                ],
                cancellationToken);
            if (written.KnowledgeSourceGone)
            {
                // Removed while this run read the site: the writer took the source's row and found it archived, so nothing
                // was written and the cursor stays where the removal left it.
                logger.LogInformation("Knowledge source {KnowledgeSourceId} was removed during its sync; nothing was written.", source.Id);

                return new KnowledgeSourceSyncResult(KnowledgeSourceSyncCodes.Archived);
            }

            stage = "cursor";
            var cursor = changed.IsComplete ? startedTime : NewestOf(changed.Pages, source.LastSyncedTime);
            var stalled = !changed.IsComplete && cursor == source.LastSyncedTime;
            var fullPassTime = fullPass == KnowledgeSourceFullPass.Complete ? startedTime : source.LastFullPassTime;
            var cursorMoved = false;
            string? cursorCode = null;
            if (cursor != source.LastSyncedTime || fullPassTime != source.LastFullPassTime)
            {
                cursorMoved = await SaveCursorAsync(source, cursor, fullPassTime, cancellationToken);
                cursorCode = cursorMoved ? null : KnowledgeSourceSyncCodes.CursorConflict;
            }

            // A page counted restricted is not also counted unverified (a later lookup in this run told it).
            unverified.ExceptWith(restricted);
            var result = new KnowledgeSourceSyncResult(stalled ? KnowledgeSourceSyncCodes.ListingStalled : KnowledgeSourceSyncCodes.Synced)
            {
                Added = written.Added,
                Updated = written.Updated,
                Unchanged = written.Unchanged,
                Removed = written.Removed,
                RestrictedPages = restricted.Count,
                UnverifiedPages = unverified.Count,
                OversizedPages = oversized,
                PlainTextPages = plainText,
                OverChunkLimitPages = written.LeftOutForChunks,
                ReimportedPages = reimported,
                ListingComplete = changed.IsComplete,
                ListingStop = changed.Stop,
                FullPass = fullPass,
                FullPassReason = fullPassReason,
                ReimportStop = reimportStop,
                CursorMoved = cursorMoved,
                CursorCode = cursorCode,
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

    // The newest modified time of the pages an incomplete listing returned (oldest change first, so every page before it
    // was listed), never before the cursor already stored: the pages up to that were imported by an earlier sync.
    private static DateTime? NewestOf(IReadOnlyList<ConfluencePage> pages, DateTime? current)
    {
        if (pages.Count == 0)
        {
            return current;
        }

        var newest = pages.Max(x => x.LastModifiedUtc);

        return current == null || newest > current.Value ? newest : current;
    }

    private static HashSet<string> IdsOf(IEnumerable<ConfluencePage> pages, ConfluencePageAccess access)
    {
        return pages
            .Where(x => x.Access == access)
            .Select(x => x.Id)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static HashSet<string> RefIdsOf(IEnumerable<ConfluencePageRef> pages, ConfluencePageAccess access)
    {
        return pages
            .Where(x => x.Access == access)
            .Select(x => x.Id)
            .ToHashSet(StringComparer.Ordinal);
    }

    // Why a complete full-pass listing is not trusted, or null: empty while documents are stored, or it would archive more
    // than half of more than SuspectListingFloor stored documents (a site answering a wrong or cut scope, not a real purge).
    private static string? SuspectReason(int listed, int stored, int archived)
    {
        if (listed == 0 && stored > 0)
        {
            return KnowledgeSourceSyncCodes.PageListingEmpty;
        }

        return stored > SuspectListingFloor && archived * 2 > stored ? KnowledgeSourceSyncCodes.PageListingShrunk : null;
    }

    // The page's own web link, or its by-id link when the own one (a title slug in it) is longer than the column holds.
    private static string SourceUrlOf(ConfluencePage page)
    {
        if (page.WebUrl.Length <= ProjectImportedDocument.MaxSourceUrlLength)
        {
            return page.WebUrl;
        }

        var site = new Uri(page.WebUrl).GetLeftPart(UriPartial.Authority);

        return $"{site}/wiki/pages/viewpage.action?pageId={Uri.EscapeDataString(page.Id)}";
    }

    private ConfluenceCredentials? ReadCredentials(SourceState source)
    {
        try
        {
            var credentials = KnowledgeSourceCredentialsJson.Read(encryption.Decrypt(source.EncryptedCredentials));
            if (credentials == null)
            {
                logger.LogWarning("Knowledge source {KnowledgeSourceId} was not synced: its stored credentials are incomplete.", source.Id);
            }

            return credentials;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            logger.LogWarning(
                "Knowledge source {KnowledgeSourceId} was not synced: its stored credentials could not be read ({Failure}).",
                source.Id,
                FailureCodes.Describe(ex));

            return null;
        }
    }

    private async Task<List<string>> StoredPathsAsync(int projectId, string sourceKey, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectImportedDocuments
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.SourceKey == sourceKey)
            .Select(x => x.Path)
            .ToListAsync(cancellationToken);
    }

    // One conditional update after the documents were saved: only while the source is live (the query filter) and enabled,
    // its site and scope are the ones this sync listed, and its cursors are still the ones this sync read, so an
    // overlapping sync's cursor is never overwritten and a cursor is never written for a scope this sync did not list.
    private async Task<bool> SaveCursorAsync(
        SourceState source,
        DateTime? cursor,
        DateTime? fullPassTime,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var updated = await context.ProjectKnowledgeSources
            .Where(x => x.Id == source.Id)
            .Where(x => x.DisabledTime == null)
            .Where(x => x.BaseUrl == source.BaseUrl)
            .Where(x => x.SpaceKeys == source.SpaceKeys)
            .Where(x => x.LabelFilter == source.LabelFilter)
            .Where(x => x.RootPageId == source.RootPageId)
            .Where(x => x.LastSyncedTime == source.LastSyncedTime)
            .Where(x => x.LastFullPassTime == source.LastFullPassTime)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.LastSyncedTime, cursor)
                    .SetProperty(y => y.LastFullPassTime, fullPassTime),
                cancellationToken);
        if (updated == 0)
        {
            logger.LogWarning(
                "Knowledge source {KnowledgeSourceId}: the cursor was not moved ({CursorCode}); the source was archived, disabled or its site or scope changed, or another sync moved it meanwhile.",
                source.Id,
                KnowledgeSourceSyncCodes.CursorConflict);
        }

        return updated == 1;
    }

    // One line per sync, ids, counts and codes only; a Warning when something other than the page budget cut it short.
    private void LogSynced(SourceState source, KnowledgeSourceSyncResult result)
    {
        var budgetOnly = result.FullPassReason is null
            or ConfluenceListingStops.BudgetReached
            or KnowledgeSourceSyncCodes.ReimportBudgetReached;
        var abnormal = result.ListingStop is not (ConfluenceListingStop.Complete or ConfluenceListingStop.BudgetReached)
            || !budgetOnly
            || result.CursorCode != null
            || result.UnverifiedPages > 0
            || result.OversizedPages > 0
            || result.OverChunkLimitPages > 0
            || result.Code == KnowledgeSourceSyncCodes.ListingStalled;
        logger.Log(
            abnormal ? LogLevel.Warning : LogLevel.Information,
            "Knowledge source {KnowledgeSourceId} synced into project {ProjectId} ({Result}): {Added} added, {Updated} updated, {Unchanged} unchanged, {Removed} archived, {Restricted} restricted, {Unverified} unverified, {Oversized} oversized, {OverChunkLimit} over the chunk limit, {PlainText} kept as plain text, {Reimported} re-imported; listing {ListingStop}, full pass {FullPass} ({FullPassReason}), re-import {ReimportStop}, cursor moved {CursorMoved} ({CursorCode}).",
            source.Id,
            source.ProjectId,
            result.ResultCode,
            result.Added,
            result.Updated,
            result.Unchanged,
            result.Removed,
            result.RestrictedPages,
            result.UnverifiedPages,
            result.OversizedPages,
            result.OverChunkLimitPages,
            result.PlainTextPages,
            result.ReimportedPages,
            ConfluenceListingStops.CodeOf(result.ListingStop),
            KnowledgeSourceFullPasses.CodeOf(result.FullPass),
            result.FullPassReason,
            result.ReimportStop is { } stop ? ConfluenceListingStops.CodeOf(stop) : null,
            result.CursorMoved,
            result.CursorCode);
    }

    private sealed record SourceState(
        int Id,
        int ProjectId,
        string BaseUrl,
        string SpaceKeys,
        string? LabelFilter,
        string? RootPageId,
        string EncryptedCredentials,
        DateTime? LastSyncedTime,
        DateTime? LastFullPassTime,
        DateTime? DisabledTime,
        DateTime? ArchivedTime)
    {
        // Never prints the encrypted credentials, nor the site or scope.
        public override string ToString() => $"SourceState {{ Id = {Id}, ProjectId = {ProjectId} }}";
    }
}
