---
paths:
  - "src/Beacon.{Core,AI,MCP,Api}/**/*.cs"
  - "src/Beacon.Core.{PostgreSql,SqlServer}/**"
  - "src/Beacon.Connector.*/**/*.cs"
---

# Data Layer

> §5.x — ORM, queries, connections. Loads when you open server code that reads or writes a database.

## Context lifecycle

§5.1 **Inject `IDbContextFactory<BeaconContext>`, never `BeaconContext` directly.** Create a short-lived context per unit of work: `await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);`.

§5.2 **Abstract context, provider-specific subclasses.** `BeaconContext` is abstract. `PostgreSqlBeaconContext` and `SqlServerBeaconContext` are the concrete types. PostgreSQL also gets `UseSnakeCaseNamingConvention()`.

§5.3 **Schema is fixed at `"beacon"`.** NOT configurable — `Beacon:Schema` set to any other value is rejected at startup by `BeaconDatabaseConfiguration.RequireSupportedSchema`. Migration snapshots bake the schema in, so another value makes `Database.Migrate()` fail with `PendingModelChangesWarning` and no migration can fix it. All entities live in this schema.

## Configuration & entities

§5.4 **Fluent API only.** All entity configuration lives in `BeaconContext.OnModelCreating()` via private `Configure{Domain}Entities()` partials. NEVER use data annotations (`[Table]`, `[Key]`, `[Column]`, `[Required]`, etc.) and do NOT introduce `IEntityTypeConfiguration<T>` classes.

§5.5 **Entity base classes:**
- `BaseEntity` — `Id` (int), `CreatedTime` (default `DateTime.UtcNow`).
- `ArchivableBaseEntity : BaseEntity` — adds `ArchivedTime` (soft delete).
- `IAttributedEntity` (an interface, not a base class) — `CreatedByUserId`, `ModifiedByUserId` (`Users.ExternalId` values, like an owner id) and `ModifiedTime`; implemented by `Query`, `Subscription`, `Recipient`, `DataContract`, `MigrationJob`, `EmbedGrant`, `AttributeDefinition`, `RowPolicy` and `TableClassification`. Set the creator where the entity is built and call `entity.RecordChangeBy(actor, timeProvider)` on every change, always from the request's `BeaconActor` (`IBeaconActorAccessor`), never from a request body; a bulk `ExecuteUpdate` sets `ModifiedByUserId` and `ModifiedTime` itself. Null for rows from before attribution was recorded.

## Queries

§5.6 **`.Select(new ...)` over `.Include()`.** Project only the fields the caller needs. EF Core auto-joins for projection — you do NOT need `.Include()` next to a `.Select(new ...)` call. Adding it is dead code and hurts performance.

§5.7 **One `SaveChangesAsync()` per handler.** Services called by handlers must NOT call `SaveChanges` themselves — the handler owns the unit of work.
- The one sanctioned exception is `ISecurityAuditRecorder.SaveWithEventsAsync`: it saves the handler's change, then the security audit events built from what that save produced (generated ids, the rows a bulk update touched), as two saves in one transaction — the caller's when one is open, else one it opens through the context's execution strategy — so the change and its events commit or roll back together.
- Use it only when an event needs the save's result; an event that needs nothing from it is staged with `StageAsync` before the handler's single save. Do not call `SaveChangesAsync` again after it, and do not wrap other saves into it.
- A governed create whose change request names the new row's id (`DataSourceService.CreateDataSource`, `RecipientService` under the approval workflow) saves the row first and then the request with `SaveWithEventsAsync`, both inside one explicit transaction through the execution strategy: two saves, one commit.
- `BackgroundTaskService` writes a background task's state (queued, job id, running, finished) as its own short writes outside the caller's unit of work, because the job runs later and elsewhere; each transition is a conditional `ExecuteUpdate` from the state it expects.

§5.8 **Pass `CancellationToken` to every async EF call.** `ToListAsync(cancellationToken)`, `FirstOrDefaultAsync(cancellationToken)`, `SaveChangesAsync(cancellationToken)`.

## Migrations

§5.9 **Dual-provider migrations are append-only.** Both `src/Beacon.Core.PostgreSql/Data/Migrations/` and `src/Beacon.Core.SqlServer/Data/Migrations/` need a new migration whenever an entity changes. NEVER edit a migration that has already been committed — add a new one.

§5.10 **Read `MIGRATIONS.md` (repo root) before you add a migration**; it has the exact commands. In short:
- PostgreSQL is scaffolded with `dotnet ef migrations add <Name> --project src/Beacon.Core.PostgreSql --startup-project src/Beacon.SampleProject --context PostgreSqlBeaconContext --output-dir Data/Migrations --framework net10.0`.
- SQL Server is written by hand (migration, Designer and snapshot), with the PostgreSQL migration's timestamp plus one second.
- A new non-nullable column needs its `defaultValue:` set by hand: EF ignores C# property initializers.
- PostgreSQL additionally uses **pgvector** (`mcp_embeddings.embedding vector(384)` + HNSW index, DB-managed and invisible to the EF model): such objects go in through `migrationBuilder.Sql(...)` and stay out of both snapshots.

## Hot paths

§5.11 **Dapper is in use alongside EF Core** for metadata extraction (`*MetadataExtractor.cs`), bulk operations, and performance-critical raw SQL — see `src/Beacon.Core/Services/MigrationService.cs`, `src/Beacon.Core/Services/SqlPageExecutor.cs` and `src/Beacon.Core/Services/InMemoryDatabaseManager.cs`. Do NOT migrate these to EF Core unless explicitly asked.

§5.12 **Migration bulk writes go through the destination engine's `IMigrationBulkWriter`** (`src/Beacon.Core/DataMigration/`), registered by its connector (`Add{Engine}Connector()`):
- PostgreSQL binary COPY,
- SQL Server `SqlBulkCopy`,
- MySQL multi-row parameterised `INSERT` (`ON DUPLICATE KEY UPDATE` for Upsert, `TRUNCATE TABLE` to clear — the server refuses a table another table's foreign key references — then `START TRANSACTION` again, since TRUNCATE commits implicitly: a run failing after the clear leaves the table empty),
- all on the run's connection and transaction. Never `context.AddRange` for >1k rows.

## Pitfalls

§5.13 **Empty-sequence aggregates blow up on Npgsql.** `Max()` / `Min()` on a possibly-empty filtered set translates to SQL that throws — guard with `.Any()` or use the `??` overload.

§5.14 **In-memory SQLite for cross-source joins.** Multi-step queries materialize intermediates into `Microsoft.Data.Sqlite` (in-memory) and run the final join there. Do not try to push cross-source joins into a single connector.

§5.15 **`dotnet format` can break DDL.** Its EF1002 fix rewrites `ExecuteSqlRaw($"… {identifier} …")` to `ExecuteSql(...)`, which turns the identifier into a parameter. The edit hook in `.claude/settings.json` runs `dotnet format`, so check the diff of a file that uses `ExecuteSqlRaw`.
