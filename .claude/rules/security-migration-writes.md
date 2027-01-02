---
paths:
  - "src/Beacon.Core/DataMigration/**"
  - "src/Beacon.Core/Handlers/DataMigration/**"
  - "src/Beacon.Core/Services/Migration*.cs"
  - "src/Beacon.Core/Configuration/MigrationOptions.cs"
  - "src/Beacon.Connector.*/*Migration*.cs"
---

# Data migration: the only write path

> §1.14 in detail. The SQL side of a migration is in `data-layer.md` (§5.12).
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.14 Switches and target

- It is off unless the host sets `Beacon:Migrations:Enabled` — a deployment lock: the endpoints are not mapped, `MigrationWritePolicy` and `MigrationService` refuse to create or run, and no data source can be marked.
- It writes only into a data source an Admin marked `AllowMigrationWrites` (`SetDataSourceMigrationWritesCommand`, audited in `AppSettingHistory` and the `MigrationWritesChanged` security event), never a host-managed or `IsReadOnly` one, checked at create, before every run and by the writer before it decrypts the destination's credentials.

## §1.14 Writing and reading

- It writes only through the destination connector's `IMigrationBulkWriter` (an engine without one fails before decryption), on the run's one connection and one transaction — clear, primary key lookup and every chunk — so a run commits or rolls back whole (no row-by-row fallback; MySQL's implicitly committing clear excepted, §5.12); a writer never opens, commits or rolls back a connection or transaction itself.
- Beacon never reads a write target: `IDataSourceConnectionResolver` and the metadata scan refuse it (`MigrationWriteTargets.EnsureReadable`), and project listings MCP and AI read use `WhereReadable()` — a new read path must connect through the resolver, and a new project listing must filter (`WhereReadable()` also leaves disabled sources out).
- Migration reads use their own `Beacon:Migrations:MaxRows` budget and run the job's steps in-process (no query is stored to run them).

## §1.14 Runs

- A job runs once at a time: the run row is claimed in a serializable transaction (a serialization conflict is tried once more) that refuses a second run while one is starting or in progress (the response's `RunInProgress`, 409 on the route, a `run_in_progress` security event; the service does not throw) and closes Running rows older than the job's timeout plus a margin as abandoned;
  - a run is stopped after the job's `TimeoutMinutes` (clamped to 1–1,440), its commit is never cancelled (a failed commit is recorded as `commit_unknown`, never rolled back or retried), its write holds the job's destination lock taken without waiting (`MigrationRunLock`: PostgreSQL advisory, SQL Server applock, MySQL `GET_LOCK`; busy → `destination_busy`, nothing written), and its row is always closed.
- A manual run started as a background task (`StartMigrationJobRunCommand`, `BackgroundTaskKind.MigrationRun`) runs exactly this path as its requester, after re-checking that they still hold MigrationOperator (`BackgroundTaskRequesterPermissions`) and meet `MigrationJobAccess` and the write policy; it never bypasses or replaces any of these rules.
