---
paths:
  - "src/Beacon.Core/ChangeApprovals/**"
  - "src/Beacon.Core/Handlers/{Approvals,AdminSettings,DataSources}/**"
  - "src/Beacon.Core/Authorization/ReviewerAuthority.cs"
  - "src/Beacon.Core/Data/Entities/ChangeApprovalRequest.cs"
  - "src/Beacon.Core/Configuration/ApprovalWorkflowOptions.cs"
  - "src/Beacon.Api/ApprovalWorkflowStartupNote.cs"
  - "src/Beacon.Core/Services/{ApprovalWorkflowReport,DataSourceService,RecipientService,StoredValueReEncryptionService}*.cs"
  - "src/Beacon.Tests/Unit/{ChangeGovernance,DataSourceDisable}/**"
---

# Change approvals: data-source connections and the LLM connection

> §1.1 in detail — held data sources, submission and decision, kinds 4 and 5. Kind 6 (the Admin role) is in `security-users-roles.md`.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.1 A held data source

- While `ApprovalWorkflow.CoversDataSourceConnections` is on, the resolver also holds a governed source (`DataSource.ApprovedTargetHash` set, never host-managed) right after the disabled check, on its three paths (`GetConnectionString`, `GetConnectionData`, `GetWriteConnectionString`):
  - `"none"` (created, not yet approved) is refused before decrypting,
  - any other hash once the decrypted connection's keyed definition hash (`ConnectionDefinitionHasher`, secrets left out, so a rotation still connects) is not it —
  - `DataSourceAwaitingApprovalException` (generic message), `NotificationFailureReasons.DataSourceAwaitingApproval` for a run (409 when requested);
  - `InspectTransport` is not gated, and the resolver (`IDataSourceDefinitionReader`) is the only place a stored connection becomes a definition hash.
- Every prod `new DataSource { … }` is pinned by `HeldSourceProjectionTests`.

## §1.1 Submission

- Submission (`DataSourceService`): a create under coverage is saved held (`"none"`, no engine probe, no Api import) with its kind-4 request in one transaction;
  - an update is planned and its engine probe (when one runs) made before the transaction, then takes the source's row first and plans again, and a change of any non-secret setting is saved, submitted (another person's pending change → 409, the requester's own superseded) and holds the source (no probe, no re-scan) — a source not governed yet is governed under its old definition, an unreadable stored connection counts as changed;
  - a change of the secrets alone stays an immediate rotation (a source whose inspector gives no definition: every change is governed);
  - only a change that waits needs a named requester (403);
  - the engine probe runs once at approval (`IHeldDataSourceProbe`, after a stale pre-check and before the decision transaction; mismatch, unreachable server or disabled source → 409, the request stays pending).
- Coverage off: a definition change resets the hash to null and supersedes the pending requests; a delete supersedes them in the same save.

## §1.1 Decision

- Decision (`ChangeApprovalService`): Approvers decide kind 4 under four eyes;
  - the approval locks the source's row, compares the stored definition through `IDataSourceDefinitionReader` (stale → 409), records its hash under the current key, and after the commit enqueues the metadata refresh (an API source without endpoints imports them);
  - a connection shown only by its fingerprint needs a comment;
  - the detail shows the links live and never loads `EncryptedPayload`.
- Kind 5 (the LLM connection) is read only by a live Admin (`ChangeApprovalScope.IsLiveAdmin`) and decided only by one (`KindRefusal`, 403, the requester included).
- Every decision (approve and reject, every kind) checks the reviewer again inside its transaction, right after the resource's lock, through `IReviewerAuthority` — never the request-cached accessors:
  - it takes the reviewer's `Users` row (no-op update; role changes, disable and archive write that row) and re-reads it —
  - gone, disabled, archived or a stale session stamp → 403,
  - a live Admin still for kinds 5 and 6, the Approver permission (or Admin) for the other kinds wherever the route's permission filter applies —
  - and every retried attempt checks again.

## §1.1 The LLM connection (kind 5)

- Under `CoversLlmConnection`, `LlmConnectionApproval` stages an Admin's change of provider, endpoint, region or auth mode (or a first stored provider over `Beacon:LLM`): the whole resulting connection, credentials included, encrypted in `ChangeApprovalRequest.EncryptedPayload` (never selected into a DTO or a view), the other settings saved in the same unit of work (`IAppSettingsStager`), the stored connection live until approval;
  - credentials-only, model-only and `test-llm` stay immediate;
  - the decision (and the Admin check) is made on the stored settings read in the save's own unit of work, never the settings cache.
- The approval checks the payload against the reviewer's view and `DemandInstalled` before deciding, writes only the connection (history attributed to the requester, `AdminSettingsChanged`, never the limit rows) and applies it after the commit (a failure to apply is logged as an Error and answers 409, the approval standing);
  - the payload is wiped on approve, reject, supersede, stale-on-approve and lazy expiry (`LlmConnectionRequestDays`, on list, detail, submit, decide and the re-encryption run).

## §1.1 Key change

- `IStoredValueReEncryptionService` re-encrypts payloads, rewrites keyed kind-4 hashes through `IDataSourceDefinitionReader`, and counts pending kind-5 requests (and kind-4 hashes it cannot recompute) under a previous key as `UnresolvedKeyDependencies`.
