---
paths:
  - "src/Beacon.Core/SecurityAudit/**"
  - "src/Beacon.Core/Data/Interceptors/**"
  - "src/Beacon.Core/Data/Entities/{AppSettingHistory,ManualQueryExecutionLog,McpAuditLog,McpAuditStatement}.cs"
  - "src/Beacon.Core/Services/{SqlExecutionAudit,ManualQueryExecutionLogger}*.cs"
  - "src/Beacon.Core/Services/Retention/{ContentExpiry,ExecutionLogRetentionService}.cs"
  - "src/Beacon.MCP/Services/Mcp{Audit,Signal}*.cs"
  - "src/Beacon.Api/{AuditTableSealingStartupCheck,RetentionScheduleStartupCheck,SecurityAuditStartupNote}.cs"
  - "src/Beacon.Api/Authentication/SignInAudit.cs"
  - "src/Beacon.Core/Handlers/{SecurityAudit,ExecutionLog,McpAudit}/**"
  - "src/Beacon.Tests/Unit/{SecurityAudit,ExecutionLog}/**"
---

# Audit: security events, seals, execution log

> §1.7 in detail.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.7 Security events

- Learning signals (`McpSignalService`) are recorded for the SQL-carrying tools only; see §9.5.
- Every security-relevant action (sign-ins, identities, roles, keys, project access, data sources, delivery, settings, approvals, ownership, tasks, curation, data contracts, migration jobs) records one event in the security audit sink, the append-only `SecurityAuditEvents` table, through `ISecurityAuditRecorder`: **stage** it in the change's own unit of work (`StageAsync`, or `SaveWithEventsAsync` when the event needs generated ids) so it commits and rolls back with the change;
  - use `RecordAsync` only where there is no unit of work (a sign-in, a refusal, a read), never to replace staging.
- A successful sign-in records through `RecordRequiredAsync` (`SignInAudit`): under `Beacon:Audit:Required` (off by default) an event it cannot write refuses the sign-in (generic failure, no session, `SecurityAuditUnavailableException`, Error 9115), except a break-glass sign-in, which records through `RecordExemptAsync` and is admitted without its event (Error 9116, ids only);
  - a refused sign-in that just committed a required password change answers to sign in with the new password;
  - a failed sign-in or a refusal keeps the log fallback (9107), and audited reads fail closed through `SecurityAuditReads` whatever the setting.
- New actions go into `SecurityAuditActions` (`{category}.{snake_past_tense}`) and the UI catalogue.

## §1.7 Verification

- The scheduled security event verification (`SecurityAuditVerificationService`) re-checks up to `RecheckEventsPerRun` already checked events per run and carries its counts in the sealed `audit.verified` checkpoint's details (no schema): the events up to the checkpoint from a date the purge cannot reach yet (`CountMargin` past the retention cutoff), the newest id read and the events above the checkpoint up to it;
  - a later run that counts fewer or more fails (`events_missing`, `events_added`, `tail_events_missing`, 9108), an id passed as never committed stays informational, and counts are not compared while the retention has moved past the date counted from.
- Its completed runs leave the `security-audit-verify` heartbeat, which `RetentionScheduleStartupCheck` warns about once the first security event is older than the job's window.

## §1.7 MCP audit seal

- MCP audit rows (`McpAuditLog` with their `McpAuditStatement`s) are sealed the same way
  - (`McpAuditSeal`: HMAC under a store key derived from the integrity keys, over every field and the statement set, unique `AuditGuid`; sealed by `SecurityAuditInterceptor` after `ContentRetentionInterceptor`, which also refuses changing or deleting them through the change tracker)
  - and verified by `IMcpAuditVerificationService` inside the scheduled security audit verification (new rows by id, plus a rolling re-check of `RecheckRowsPerRun` rows already checked, plus a row count up to the checkpoint against the last one, so a checked row changed or deleted later fails);
  - rows from before the seal are `unsealed`, never `modified`: at or below the row the once-recorded `audit.mcp_audit_sealing_started` event names (`McpAuditSealingStartup`, which also warns when the context lacks `SecurityAuditInterceptor` and logs an Error while the seal columns are missing), or dated by their own time within the upgrade grace of that start —
  - any other row without a seal is `modified`;
  - a seal of the next version is `unknown_version` (Warning).
- Until the seal migration is applied, `McpAuditService` writes a row the schema refuses without the seal columns (`IMcpAuditSealSchema`) — never drop it.
- A field added to the MCP audit row goes into a new `McpAuditSeal.CurrentVersion`.

## §1.7 Execution log and settings history

- The non-MCP **execution log** (`ManualQueryExecutionLog`, `ISqlExecutionAudit`) gets a Started row before every statement Beacon runs on a data source for its own features (`GatedSqlRunner`, documentation enum discovery, data contract rules, the gold SQL replay of a golden-case promotion) and is closed with `CancellationToken.None`;
  - it records the caller as `TriggeredByUserId` (`Users.Id`, never a name or external id), never parameter values, and a failure only as the database's error redacted as with PII detection on (whatever the caller's setting) or Beacon's generic text;
  - its read and export (every row for an Auditor or Admin, the rows of the data sources it may read for anyone else on those routes) mask the SQL's literals (`SqlCommentStripper.MaskLiterals`) and the export writes formula-like cells as text;
  - `Beacon:Audit:ExecutionLog:Required` (off by default) refuses a statement whose row cannot be written and fails startup without an `ISqlExecutionAudit`;
  - `Beacon:Audit:ExecutionLog:RetentionDays` (unset: kept forever) drives `IExecutionLogRetentionService`.
- A new provider execute call writes it or is listed as exempt with its reason in `SqlExecutionPathCoverageTests`.
- Its rows (`ManualQueryExecutionLog`) and the settings history (`AppSettingHistory`) are sealed like the MCP audit rows (`AuditTableSeal` over `AuditTableStores`, each under its own store key; `ISealedAuditRow`; sealed and kept append-only by `SecurityAuditInterceptor`) and verified by `IAuditTableVerificationService` in the same scheduled run (actions `audit.execution_log_verified` / `audit.setting_history_verified`, sealing starts `…_sealing_started` recorded by `AuditTableSealingStartup`);
  - their retention windows come from `IAuditTableRetention` (default: the data retention job's `execution-log` window; the settings history is never purged), so the row count only covers rows a purge cannot reach;
  - the content expiry clears an execution log row and re-seals it in the same conditional update only when its seal verified (`ContentExpiry.ClearSealedAsync`), and the execution log's close (`SqlExecutionAudit`) does the same, and anything else that rewrites a row must too: verify, write the new seal in the same statement, conditional on the old `Hmac`.
- Before the migration `AddAuditTableSeal`, `AuditTableSealSchema` (catalog read, kept) makes the interceptor write their rows without the seal after the save, the verification pass over them and the content expiry clear them unsealed — never fail the save;
  - the content expiry leaves a row whose seal this node cannot read (`unknown_version`, unknown key) whole;
  - an intact row past the retention is a Warning, not a failure;
  - Beacon.Api's `AuditTableSealingStartupCheck` records the sealing start.
- A field added to one of them goes into a new `AuditTableSeal.CurrentVersion`.

## §1.7 Database privileges

- Append-only DDL (REVOKE / trigger) is documented for the host DBA, never shipped.
