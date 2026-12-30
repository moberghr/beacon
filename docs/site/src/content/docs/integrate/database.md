---
title: Metadata database
description: "Where Beacon keeps its own data: PostgreSQL with pgvector or SQL Server, the fixed beacon schema, how to create and migrate it, and how to hand Beacon your own NpgsqlDataSource."
---

Beacon stores its own data (users, projects, data sources, queries, subscriptions, runs, audit rows, grounding) in a **metadata database**. This is separate from the databases Beacon monitors, although it can live on the same server.

## Choose a provider

| | PostgreSQL | SQL Server |
|---|---|---|
| Package | `Moberg.Beacon.Core.PostgreSql` | `Moberg.Beacon.Core.SqlServer` |
| Registration | `.UsePostgreSql(...)` | `.UseSqlServer(...)` |
| Naming | snake_case tables and columns | Pascal case |
| Semantic retrieval | `pgvector` column + HNSW index | Vectors compared in memory |
| Extra requirement | The `vector` extension must be available on the server | None |

Both providers carry their own EF Core migrations and are kept in step: every schema change ships for both.

## The `beacon` schema

Everything lives in the schema `beacon`, including the migration history table (`beacon.__EFMigrationsHistory`). The schema is **not configurable**: migration snapshots name it, so `Beacon:Schema` set to anything other than `beacon` makes startup fail with an explanation. Leave the key unset.

## Registration

```csharp
// Connection string from ConnectionStrings:BeaconContext
.UsePostgreSql();

// Explicit connection string
.UsePostgreSql(connectionString);

// Your own NpgsqlDataSource: Aspire, Entra passwordless auth, a shared pool
.UsePostgreSql(sp => sp.GetRequiredService<NpgsqlDataSource>());
.UsePostgreSql(dataSource);

// SQL Server
.UseSqlServer();
.UseSqlServer(connectionString);
```

The overloads that also take a `schema` argument are obsolete (removed in 6.0): they accept only `"beacon"` and otherwise ignore it.

`UsePostgreSql` / `UseSqlServer` register an `IDbContextFactory<BeaconContext>` and a scoped `BeaconContext` (Data Protection persists its key ring through it). Call them **last** in the `AddBeaconServices(...)` chain: they return `IServiceCollection`, and connectors, `ExposeDbContext` and `ExposeDocs` must come before.

### Bringing your own `NpgsqlDataSource`

When you pass a data source (or a factory resolved once from the root provider), Beacon:

- runs `SET search_path TO "beacon", public` on every connection it opens, so its unqualified SQL and the `vector` type resolve;
- does not need `UseVector()` on your data source, because it never binds the vector type;
- requires connection reset to stay on (no `No Reset On Close=true`) and `Multiplexing` off, and refuses a data source with either the first time it builds its context: the search path it sets would otherwise survive the connection's return to the pool, or leak into commands sharing it, and run your own queries against Beacon's schema.

With a connection string, Beacon builds its own data source with `SearchPath=beacon,public`.

## Creating and migrating the schema

**Beacon does not migrate its schema by itself.** Create the **database** first (`CREATE DATABASE beacon;`, or `POSTGRES_DB=beacon` for the container image). Beacon creates the schema and tables, not the database. Then call `UseBeacon` once at startup, after `builder.Build()`:

```csharp
var app = builder.Build();

// Creates the beacon schema if missing, applies pending EF Core migrations, then adds missing system roles.
Beacon.Core.ServiceConfiguration.UseBeacon(app.Services, createSchema: true);
```

`UseBeacon` is a plain static method on `Beacon.Core.ServiceConfiguration` (several Beacon packages have a class called `ServiceConfiguration`; use the full name). It is synchronous.

| Situation | Approach |
|---|---|
| One instance, or a dev machine | `UseBeacon(app.Services, createSchema: true)` at startup. |
| Several instances starting together | Run migrations once, from a deployment step, a dedicated migrator process, or an idempotent SQL script, rather than from every replica. |

A migrator process that does not compose Beacon (it only shares the application's database) calls the standalone migrator of its provider instead of `UseBeacon`, which would need Beacon's whole application layer registered:

```csharp
// PostgreSQL, over the application's own data source (an Entra-token one, say) or a connection string.
await Beacon.Core.PostgreSql.BeaconPostgreSqlMigrator.MigrateAsync(dataSource);

// SQL Server.
await Beacon.Core.SqlServer.BeaconSqlServerMigrator.MigrateAsync(connectionString);
```

Both create the `beacon` schema when it is missing, apply the pending migrations and add the missing [system roles](#system-roles); both are idempotent. Over a shared PostgreSQL data source the migrator refuses one with `Multiplexing` or `No Reset On Close`, as `UsePostgreSql` does.
| The application login cannot create schemas or extensions | Pre-create the `beacon` schema (and on PostgreSQL the `vector` extension) as an administrator, grant the application login ownership of the schema, then call `UseBeacon(app.Services)` without `createSchema`. |

### System roles

`UseBeacon` and the standalone migrators end by adding the system roles that are missing: Admin, Editor, Viewer and the six [functional roles](/security/authorization/#holding-a-permission). They exist before the first request on every host, also with user management off or with `HostOwnsSignIn` on, so a host that provisions its own users does not call `IRoleService.SeedSystemRolesAsync()` first. Existing roles are never changed, nothing is written when none is missing, and instances that seed at the same time add each role once.

`UseBeacon` reads the functional roles' names from `Beacon:Authorization:Roles`. A standalone migrator reads no configuration and uses the default names. If you rename functional roles, pass it your mapping; otherwise it also adds each renamed role under its default name, a role that grants nothing:

```csharp
var roleMapping = configuration.GetSection(RoleMappingOptions.SectionName).Get<RoleMappingOptions>() ?? new();
await Beacon.Core.PostgreSql.BeaconPostgreSqlMigrator.MigrateAsync(dataSource, roleMapping);
```

`RoleMappingOptions` is in `Beacon.Core.Configuration`. An invalid mapping throws before the database is touched. `UseBeacon` logs a warning when a role of yours already has a functional role's name; a standalone migrator does not log, and leaves that role as it is too.

Migrations applied from a SQL script or with `dotnet ef database update` add no roles: run a migrator or `UseBeacon` afterwards.

### pgvector on PostgreSQL

One migration runs `CREATE EXTENSION IF NOT EXISTS vector;` and adds a `vector(384)` column with an HNSW index. The extension must be **available** on the server (`SELECT * FROM pg_available_extensions WHERE name = 'vector';` returns a row) and the migrating login must be allowed to create it, or an administrator must install it first.

- Azure Database for PostgreSQL – Flexible Server: add `VECTOR` to the `azure.extensions` server parameter.
- Amazon RDS / Aurora PostgreSQL: pgvector is available on current engine versions.
- Self-hosted: install the pgvector package for your PostgreSQL major version, then restart.

**Searches for signed-in or public documents compare every vector they may return.** When a caller is served a narrower [document audience](/mcp/confluence/#audience) than the project, Beacon does not use the HNSW index: the index knows no audience and can leave out documents, most of all on a site of pages made from one template. The search finds every document, and its time grows with the number of text chunks the project's documents have. Measured on PostgreSQL 17 with default settings on a laptop, one search at a time, in a database of 950,000 vectors:

| Chunks the caller may read | Typical search | Without parallel workers |
|---|---|---|
| 1,000 | 15 ms | 25 ms |
| 10,000 | 40 ms | 40 ms |
| 50,000 | 0.25 s | 0.25 s |
| 200,000 | 0.3 s | 0.65 s |
| 500,000 | 0.4 s | 2.6 s |

A chunk is a few sentences. The first search after a restart takes longer, as the vectors are read from disk. Searches at the same time share the server's processors: with 8 at once, 50,000 chunks took 0.2 s each and 200,000 took 1.3 s. For a public assistant with many visitors, keep its project well below 100,000 chunks, or put documents that belong to other readers in a project of their own.

**Under the row-data lock, the documentation search compares every vector too.** While `Beacon:Mcp:ForbidRowDataToLlm` is on, a documentation chunk that may list values read from the data is left out of prompts. So that such chunks do not take the places of the ones that may be sent, Beacon reads more of the nearest chunks than it sends: 16 times the limit, up to 256 chunks. With a limit of 16 or more that is 256, and with a limit above 256 it reads only as many as the limit, so a chunk that is left out then does take a place. It ranks them without the HNSW index, which returns too few rows for that, so the times above apply to the number of chunks in the project. A chunk that may be sent but lies further down than those candidates is not found. Without the lock the search uses the index, as before.

If the extension is installed in `public`, Beacon's search path (`beacon, public`) finds it.

### Generating SQL instead of migrating at runtime

Migrations live in the provider assemblies. To produce a script from a checkout of the Beacon repository:

```bash
dotnet tool install --global dotnet-ef
dotnet ef migrations script --idempotent \
  --project src/Beacon.Core.PostgreSql \
  --startup-project src/Beacon.SampleProject \
  --context PostgreSqlBeaconContext \
  --output beacon-postgresql.sql
```

The startup project needs `ConnectionStrings:BeaconContext` configured. `--context` is required because the sample host has more than one `DbContext`. The migrations create the `beacon` schema and the `vector` extension themselves.

## Sizing and housekeeping

- Run history, MCP audit rows and learning signals grow with use. Set `Beacon:Mcp:Audit:RetentionDays` and schedule the audit purge (see [Background jobs](/integrate/background-jobs/#recurring-maintenance-jobs)); learning signals are cleaned by the `CleanupOldSignals` job after the project's retention period (90 days by default).
- Back up the metadata database like any application database. It holds encrypted connection strings and tokens; they are useless without `Beacon:EncryptionKey`, so keep the key's backup separate.
- Beacon's own data access uses short-lived contexts from `IDbContextFactory<BeaconContext>`; size the pool for your job runner's worker count plus web traffic. The reference host caps Warp at `min(2 × CPU count, 20)` workers for this reason.
