---
paths:
  - "src/Beacon.Core/KnowledgeSources/**"
  - "src/Beacon.Core/Handlers/KnowledgeSources/**"
  - "src/Beacon.Core/HostDocs/**"
  - "src/Beacon.Core/Configuration/KnowledgeSource*.cs"
  - "src/Beacon.Core/Data/Entities/Projects/ProjectKnowledgeSource.cs"
  - "src/Beacon.Api/Endpoints/KnowledgeSourcesEndpoints.cs"
  - "src/Beacon.Api/KnowledgeSourceStartupWarning.cs"
  - "src/Beacon.SampleProject/Warp/Jobs/KnowledgeSourceJobs.cs"
  - "src/Beacon.Tests/Unit/{KnowledgeSources,HostDocs}/**"
---

# Knowledge sources (Confluence)

> §1.18 in detail.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.18 Lock, hosts and client

- `Beacon:KnowledgeSources:Enabled` is a deployment lock (`KnowledgeSourceOptions`, default off, no Admin setting lifts it): while off the routes (`KnowledgeSourcesEndpoints`) are not mapped, every handler refuses through `KnowledgeSourceInput.RequireEnabled` and `KnowledgeSourceHostPolicy` (`KnowledgeSourceRefusedException`, 400, whoever asks, in-process callers included), `KnowledgeSourceSyncService` answers `knowledge_sources_off` without an outbound call, and `KnowledgeSourceScheduledSync` starts nothing.
- `Beacon:KnowledgeSources:AllowedHosts` (exact or `*.example.com`, ASCII, never an IP, checked at startup by `KnowledgeSourceOptionsValidator` by position only) and `MaxPagesPerSync` (1 to 100000) bound the feature; the regulated profile requires a host list while it is on (`KnowledgeSourceProfileSettings`, `RegulatedProfile.KnowledgeSourceAllowedHostsKey`).
- A site URL passes `IKnowledgeSourceHostPolicy.EnsureAllowed` on create, update, test and again in the sync's client: https only, default port, no user info, query or fragment, plain path segments, a listed host; a refusal names the rule, never the URL or host.
- Confluence Cloud only, read only: the client (`ConfluenceClient`, named client `BeaconHttpClients.Confluence`) only reads, follows no redirect (`RedirectRefusalHandler`), caps a response (`ConfluenceMaxResponseBytes`, 8 MiB) and a call (`ConfluenceTimeout`), logs no request URI (`RemoveAllLoggers()`), and connects only to addresses `DataSourceOutboundAddresses` allows (`OutboundAddressCheckHandler`, refusals through `KnowledgeSourceHostPolicy.AddressRefused`);
  - scope values (space keys, labels, root page id) are validated before they enter CQL (`ConfluenceClient.ScopeCql`).
- **Startup:** `KnowledgeSourceStartupWarning` logs one Warning (9125) while the feature is on and `AllowedHosts` is empty.

## §1.18 Credentials and access

- **Credentials:** the account e-mail and API token are encrypted with `IEncryptionService` into `ProjectKnowledgeSource.EncryptedCredentials` (`KnowledgeSourceCredentialsJson`), are never returned (the list reads no credential column), never logged, and the request records print them redacted (`RedactedPrint`; `SourceState` and `StoredSource` print ids only);
  - `IStoredValueReEncryptionService` re-encrypts them under the current key (a new credential store joins it);
  - an update that changes the site's host needs new credentials (`SiteChangeNeedsCredentialsMessage`, also on test), and a replacement needs both values.
- **Access:** creating, changing, disabling, testing and syncing need `ProjectAction.Curate` through `IProjectAuthorizedRequest` (ProjectAdmin or Admin, interactive only) AND `BeaconPermissions.DataSourceAdmin` read live (`KnowledgeSourceInput.RequireDataSourceAdminAsync`); reads of the list and a sync's state need Read only.

## §1.18 Sync runs

- Every sync runs as a `BackgroundTaskKind.KnowledgeSourceSync` task (`KnowledgeSourceSyncTaskExecutor`) as the person who started it, and the nightly job (`IKnowledgeSourceScheduledSync`, `SyncKnowledgeSourcesJob`) starts each as the source's creator through `IRunAsScope`; a source without a stored creator is skipped and recorded, never run as the system.
- Right before any outbound call the executor re-checks the requester: Manage (not Curate, which an off-request scope never holds) through `IProjectAccessEvaluator` plus DataSourceAdmin through `BackgroundTaskRequesterPermissions`; a refusal is `Skipped`/`forbidden`.
- One sync per source at a time.
- **Scheduled run:** the nightly sync runs as the source's creator and is skipped when the creator has lost access, holds DataSourceAdmin only through an identity-provider role (which a job cannot read; a manual sync honours it for 15 minutes after its start) or is not a stored user (no task started, audit only); the list returns each source's newest sync task as codes, states, times and counts only.

## §1.18 Content and archiving

- **Content:** a page whose own or any ancestor's read restriction cannot be ruled out is never imported, is counted, and its stored document is archived;
  - a page the full pass no longer lists readable is not imported either;
  - a page whose restriction could not be told (`Unverified`) is not imported and its stored document is kept, a page whose answer exceeds `ConfluenceMaxResponseBytes` even alone is left out (oversized), and a page whose markup cannot be converted is kept as plain text;
  - each is counted, and a run with any of these, or with a listing, full pass or cursor that did not finish, ends `synced_partial` (the task succeeds with a warning count, the next sync continues; a changed-pages listing whose cursor cannot move ends `listing_stalled`, a run past `SyncTimeout` (1 hour) `sync_timeout`).
- The full pass (`FullPassInterval`, 23 hours, so the nightly run is normally one) lists every page id of the scope and archives documents only when that listing is complete and does not look wrong: an empty listing while documents are stored (`page_listing_empty`), or one that would archive more than half of more than `SuspectListingFloor` (10) stored documents (`page_listing_shrunk`), archives and imports nothing and the pass runs again at the next sync;
  - it also imports the readable listed pages that have no live document, within what is left of `MaxPagesPerSync` (`reimport_budget_reached`, `reimport_stopped` leave the pass incomplete).
- The cursors move only after the documents were written, by a conditional update (`cursor_conflict` when it is not written).
- Documents go through `IImportedDocumentWriter` under the source key `confluence:{id}`; `HostDocsSynchronizer` never touches a document with a `KnowledgeSourceId`.
- Page text is data (§1.17): `ProjectSearchTool`, `ProjectGetDocumentationTool` and `GetContextTool` render a knowledge source's title, path, source key, version and snippet through `PromptData.OneLine`, and its link only through `ImportedDocumentSource.LinkOf` (https only);
  - `ProjectGetDocumentationTool.FormatImportedDocument` hands a knowledge source's page body to the client through `PromptData.Neutralise` inside one `PromptData.Fence` block labelled `knowledge source page` (the header lines stay outside it, a host document's output is unchanged);
  - a host `ExposeDocs` source key starting with `confluence:` (any case, `KnowledgeSourceSyncService.SourceKeyPrefix`) is refused at registration (`HostDocsRegistration`), so host and knowledge source documents never share a key;
  - the embedded text prefix (`ImportedEmbeddingText`) is one line too;
  - retrieval of its chunks stays filtered by the caller's authorized `projectId` (§1.12).

## §1.18 Audit

- **Audit** (`ISecurityAuditRecorder`; ids, counts and codes only, never a name, URL, e-mail, token or page text):
  - `knowledge_sources.source_created`, `.source_updated`, `.source_disabled`, `.source_enabled`, `.connection_tested`, `.sync_requested` (staged with the task's row, also for the nightly start, `trigger` = `scheduled`),
  - `.source_synced` (`result`, `added`, `updated`, `unchanged`, `removed`, `skippedRestricted`, `unverified`, `oversized`, `plainFallback`, `reimported`, `listingComplete`, `listingStop`, `fullPass`, `fullPassReason`, `reimportStop`, `cursorMoved`, `cursorCode` and the task id;
  - a failed run only `result` = its failure code, `site_unauthorized`, `site_forbidden`, `site_unreachable`, `site_rate_limited`, `site_malformed`, `site_error`, `host_not_allowed`, `credentials_unreadable`, `sync_timeout`, … from `BackgroundTaskFailureCodes.Of`)
  - and `.sync_skipped` (reason code).
- A change adds its action to `SecurityAuditActions` and the UI catalogue, never a value to an event.

## §1.18 Serving, disabling and removing

- A source is disabled or removed, never row-deleted, and a disabled one reads nothing.
- **Serving:** `ImportedDocumentServing.WhereServed()` (documents and doc chunks) leaves out, in SQL before any paging or top-k, the documents of a knowledge source that is disabled or archived, host documents unaffected, and enabling serves them again;
  - search (keyword and the nearest-neighbour statements themselves, `GetNearestPostgresAsync`/`GetNearestInMemoryAsync`, so a vector of such a source never takes a top-k place), `get_documentation`, `get_context`, the project brief, the ask context and the REST imported-documents list all apply it, and a new read path of imported documents or chunks uses `WhereServed()`.
- **Remove:** `DELETE /beacon/api/knowledge-sources/{id}` (`RemoveKnowledgeSourceHandler`, `KnowledgeSourceRemoval`; DataSourceAdmin and Curate, as the other writes, refused while off)
  - takes the source's row first, then in one transaction archives the source and replaces its credentials with `KnowledgeSourceRemoval.RemovedCredentials` (never decryptable; `IStoredValueReEncryptionService` skips it),
  - archives every document it imported with title, text, front matter and link wiped,
  - deletes their chunks and embeddings and stages `knowledge_sources.source_removed` (`knowledgeSourceId`, `projectId`, `documents`);
  - a queued or running sync of it answers 409 (`IBackgroundTaskService.IsActiveAsync`),
  - `ImportedDocumentWriter` writes nothing for a source that is no longer live (a late sync cannot bring pages back),
  - and a removed source is not found again.
- A name is unique per project among live sources (filtered unique index; a race answers the same 400 as the check).
