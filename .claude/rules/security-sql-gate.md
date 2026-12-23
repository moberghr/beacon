---
paths:
  - "src/Beacon.Core/Services/{Validation,Providers}/**"
  - "src/Beacon.Core/Services/{GatedSqlRunner,SqlIdentifierGuard,StepSqlSaveCheck,SqlPageExecutor,InMemoryDatabaseManager,VirtualTableManager}.cs"
  - "src/Beacon.Core/Services/{QueryService,QueryExecutionPreviewService}*.cs"
  - "src/Beacon.Core/Services/Metadata/ColumnValueSampler.cs"
  - "src/Beacon.Core/{RowSecurity,SavedQueries}/**"
  - "src/Beacon.Core/Handlers/Queries/**"
  - "src/Beacon.MCP/Services/{CrossSourceQueryService,QueryExecutionService,AskSqlExecutor}.cs"
  - "src/Beacon.MCP/Tools/{DryRunTool,ProjectQueryTool}.cs"
  - "src/Beacon.AI/Services/Eval/**"
  - "src/Beacon.AI/Services/Documentation/ProjectDocumentationService.cs"
  - "src/Beacon.AI/Services/Knowledge/ValueGroundingService.cs"
  - "src/Beacon.AI/Services/Mcp/AskSqlPipeline.cs"
  - "src/Beacon.Core/Handlers/DataQuality/*DataContractHandler.cs"
  - "src/Beacon.Core/Handlers/Embed/RenderEmbedQueryHandler.cs"
  - "src/Beacon.Core/Services/DataQuality*.cs"
  - "src/Beacon.Core/Services/Security/PiiRowMasker.cs"
  - "src/Beacon.Core/Helpers/DataSourceQueryTimeout.cs"
  - "src/Beacon.Connector.*/*Provider.cs"
  - "src/Beacon.Tests/Unit/Sql*.cs"
  - "src/Beacon.Tests/Unit/RowSecurity/**"
---

# SQL execution: the gate, read-only path, row security

> §1.5 and §1.15 in detail. Loads when you open code that validates or runs SQL on a data source.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.5 The path

- `ISqlExecutionGate` (length cap → refusal of control characters other than tab/LF/CR and of every Unicode noncharacter — the parser reads U+FFFF as the end of its input → regex guardrail → dialect-aware `SqlReadOnlyAstValidator` → cross-database rule → host policy → row cap written into the SQL) → `IDataSourceProvider.ExecuteReadOnlyQueryAsync`,
  - which on PostgreSQL runs the statement inside a `READ ONLY` transaction (plus `default_transaction_read_only`) as a batch of exactly one command (`DbBatch`, so the driver refuses a second statement and the server refuses a multi-statement Parse — never a `DbCommand` the driver would split)
  - and on MySQL inside `START TRANSACTION READ ONLY` (plus `SET SESSION TRANSACTION READ ONLY`) on a connection with statement batches off;
  - BigQuery and Databricks have no read-only session, so their overrides bind the connector's own verdict (dialect-correct parser + configured project/catalog) and, on BigQuery, a dry run whose statement type must be `SELECT`.
- The validator's dialect comes from `DataSourceSqlDialect.Of(dataSource)` (BigQuery/Databricks by data source type); an unknown or null dialect is refused, never parsed with a generic grammar.
- A query step's SQL passes `IStepSqlSaveCheck` (the gate plus a blocking column check against stored metadata) before it is stored, also when an AI actor writes it.
- What runs is the gate's own `FinalSql` (the row cap is its `MaxRows` stage, never a limit applied after it), and `SqlExecutionPathCoverageTests` pins every gate user, every provider execute/validate/cost-estimate call (counted per file) and every `IDataSourceConnectionResolver` and `DbConnectionFactory` user: a new one is reviewed and listed with its reason.

## §1.5 Who runs through it, and the bounds of a read

- MCP call sites (`ProjectQueryTool`, `QueryExecutionService`, `CrossSourceQueryService`, `DryRunTool`, `McpEvalService`, saved-query tools) and Beacon's own features alike
  - (the embed render runs only through the saved-query executor, `ISavedQueryRunner`, PII forced on and the row cap at most `Beacon:Embed:MaxRows`, pinned by `SqlExecutionPathCoverageTests`):
  - previews, subscriptions, AI actor checks, migration reads and column value samplers run through `GatedSqlRunner` (read-only always on, a mandatory row cap, `Beacon:Query:MaxExecutionRows` cap, a migration read's own `Beacon:Migrations:MaxRows` — written into the SQL, also on a final query's in-memory join;
  - on the engines the database provider serves (PostgreSQL, MySQL, SQL Server, Synapse, Snowflake) the read also stops one row past it through `IRowCappedReadOnlyExecution`, which BigQuery (it stops reading the job's pages) and Databricks (it sends that bound as the statement's `row_limit`, with a 16 MiB `byte_limit` whose cut fails the run) also implement;
  - every `DatabaseProvider` read, capped or not, every BigQuery read and the in-memory join's final read fail past the `Beacon:Query:MaxResultBytes` byte budget (`ResultByteBudget`, estimated as rows arrive, never truncated);
  - read without a cap, a BigQuery or Databricks result over the connector's 10,000 rows fails, never truncates (each BigQuery job carries `MaximumBytesBilled`: the source's own, default 10 GiB, lowered by `Beacon:DataSources:BigQuery:MaxBytesBilled`);
  - a BigQuery job and a Databricks statement are cancelled on the warehouse when the wait ends (timeout or caller cancellation), Snowflake also runs under the session's `STATEMENT_TIMEOUT_IN_SECONDS`, and a warehouse source's stored `QueryTimeoutSeconds` is clamped by `DataSourceQueryTimeout` (≤ 900 s);
  - a larger result fails, never truncates — `Beacon:Query:StatementTimeoutSeconds` (default 120; a subscription's own timeout may only be shorter), the caller's cancellation;
  - a final query on the in-memory join that times out fails the run, never an empty success);
  - data-quality rules, documentation enum discovery and value-grounding probes evaluate the gate themselves and run its `FinalSql` on the read-only path with a statement timeout;
  - the in-memory join's final query passes the gate with `InMemoryJoin`.
- Rows that reach recipients (subscriptions, Custom SQL rule results) are PII-masked with `PiiRowMasker` under the linked projects' strictest PII settings;
  - so are the rows of a query or step preview (`ExecuteQueryPreviewCommand`/`ExecuteStepPreviewCommand`, stored query or draft, the page, each step's first rows and the final query by lineage, a sort on a masked column dropped) for a caller who may not Write in a project holding the data sources that run — decided by `IProjectAccessEvaluator` through `ProjectRequestAuthorizer.AllowsAsync` (no refusal, nothing logged), never by role — and the response says so (`QueryPreviewResult.PiiMasked`);
  - a caller who may write gets the rows as read (host-masked columns aside).

## §1.5 Read-only honesty per engine

- `IDataSourceProvider.SupportsDatabaseReadOnlyEnforcement` reports honestly (PostgreSQL and MySQL today;
  - SQL Server, Synapse, Snowflake, BigQuery and Databricks rely on the parser gates and a read-only login —
  - SQL Server's read-only path runs in a transaction that is always rolled back, which undoes but does not refuse, so it stays false;
  - a SQL Server statement that ends that transaction (checked with `@@TRANCOUNT` and a savepoint only Beacon knows) fails the run and logs `ReadOnlyTransactionEnded`, 7116;
  - `DataSourceReadOnlyEnforcement` surfaces `false` as a data-source badge and a save/startup warning) — do not claim coverage a provider does not have;
  - database-level read-only is defence in depth on every engine, and every data source Beacon reads needs a read-only login.

## §1.5 Comments, parsing and the row cap

- The regex guardrail judges SQL with its comments removed by the dialect's tokenizer (`SqlCommentStripper`; each comment's end computed from its own text and checked against where the engine ends it, executable comments and hints kept, anything it cannot read safely judged as written);
  - its write and stacked-statement patterns also judge that text with the inside of each string literal blanked (`SqlCommentStripper.TryMaskStringLiterals`: comments and quoted names kept, each literal's end computed from its own text by the engine's rules, every other token checked against its own text, SQL it cannot read judged unmasked — never `MaskLiterals`, which also blanks comments), the comment-hidden-write pattern without that mask;
  - `StoredSql.Flatten` removes line comments before flattening;
  - the AST stage always parses the SQL as written.
- The row cap's appended clause follows the statement's last token: trailing semicolons and comments are dropped first when the text proves them so, else the clause goes on a new line after a trailing line comment.
- `SqlAst.Parse` — every parser caller — refuses control characters, Unicode noncharacters and an END that closes no CASE (the parser would stop reading there); on PostgreSQL and T-SQL a comment marker sharing a character with another (`/*/`, `*/*`) is refused; on T-SQL an unquoted alias that is a statement keyword (`SELECT 1 COMMIT`) is refused.
- The row cap holds whatever bound the statement sets itself: a count above the cap, `LIMIT ALL`/`NULL`, an expression, `TOP … PERCENT` or `WITH TIES` is lowered to the cap in place or wrapped in a capped derived table (`own_bound_capped`), and a T-SQL statement with a WITH clause that cannot be lowered is blocked (`uncappable_bound`).

## §1.5 Cross-database and external-access rule

- A cross-database stage follows the AST validator: `SqlCrossDatabaseRule.Validate(sql, dialect, configuredDatabase)` refuses any name qualified with a database (catalog, project) other than the one the data source's connection is configured for (`IConfiguredDatabaseResolver`; none configured or unreadable → no qualifier is accepted),
  - functions and procedures that reach other servers, files or storage, Databricks paths,
  - statements that switch database, catalog, schema, role or user (`USE`, `SET ROLE`, `EXECUTE AS`, …)
  - or run SQL from a string, variable or session (`EXEC @sql`, `sp_executesql`, `EXECUTE IMMEDIATE`, `PREPARE`/`EXECUTE`, string-bodied functions),
  - and SQL it cannot parse —
  - it runs in `ISqlExecutionGate` (verdict `cross_database`, also with read-only enforcement off; skipped only for the in-memory join, `SqlGateRequest.ForInMemoryJoin`), on query save and on step execution, and a new execution path must not skip it.
- It is not applied by `IDataSourceProvider.Execute*` called directly by a host, nor by the metadata extractors (fixed catalog SQL);
  - column value samplers build their SQL only from `SqlIdentifierGuard`-validated, quoted identifiers and run it through `GatedSqlRunner`;
  - SQL Beacon builds from catalog names quotes them per dialect (`SqlIdentifierGuard.Quote`), and names carrying quote, bracket, semicolon or control characters are not ingested (`SqlIdentifierGuard.HasUnsafeCharacters`).
- The same always-on stage refuses
  - PostgreSQL `COPY … PROGRAM` / server-file `COPY`, SQL-text extension functions (`pg_background_…`, `pgr_…`),
  - Databricks network/stream/reflection/state/secret/model functions (`ai_…`, `vector_search`, `remote_query`, `secret`, `read_statestore`, …),
  - BigQuery model and object-table families by a two-part qualifier (`ML.…`, `AI.…`, `OBJ.…`, also quoted or under `SAFE.`; `project.ml.fn` is a user function and passes, a two-part call into a dataset of that name is refused) and `EXTERNAL_OBJECT_TRANSFORM`,
  - Snowflake stage, file-URL, Cortex and notification functions (`GET_PRESIGNED_URL`, `DIRECTORY`, `INFER_SCHEMA`, `ai_…`, `CORTEX.…`, `SYSTEM$SEND_EMAIL`, …),
  - T-SQL external-call procedures (`sp_invoke_external_rest_endpoint`, `sp_execute_external_script`, `sp_send_dbmail`, `sp_OA…`) and `AI_GENERATE_EMBEDDINGS`/`AI_GENERATE_CHUNKS`,
  - PostgreSQL HTTP, S3 and cloud-model extension calls (pgsql-http/pg_net `http…`, `query_export_to_s3`, `table_import_from_s3`, the `aws_*`, `azure_*`, `ai` and `google_ml` schemas),
  - MySQL `lambda_sync`/`lambda_async` and HeatWave `sys.ML_…`,
  - and, in every dialect, a relation written as a string or a Snowflake `@stage` name.
- User-defined remote or external functions cannot be told by name: the read-only login must not be granted them.

## §1.5 System catalog rule

- Right after the cross-database rule, `SqlSystemCatalogRule` (verdict `system_catalog`, same always-on scope, skipped only for the in-memory join) refuses the engine's catalog, statistics and query-history relations in every dialect, also as the table a `DESCRIBE` names:
  - system schemas and databases (`pg_catalog`/`pg_*`, `information_schema`, T-SQL `sys`, MySQL `mysql`/`performance_schema`/`sys`, Snowflake `SNOWFLAKE`, BigQuery `INFORMATION_SCHEMA`),
  - catalog-reserved names (PostgreSQL `pg_*` in any schema, SQL Server compatibility views unqualified or in `dbo`, BigQuery `__TABLES__`, SQLite `sqlite_*`/`pragma_*`/`dbstat`),
  - system table functions by exact name (T-SQL `fn_dblog`, `fn_get_sql`, …; Snowflake history, `VALIDATE`, `RESULT_SCAN`, `GET_QUERY_OPERATOR_STATS`),
  - PostgreSQL `pg_stat*`/`pg_get_*` and comment functions in any position,
  - and an unquoted PostgreSQL `ONLY` relation (the parser reads `ONLY t` as a table named ONLY).
- Beacon's own catalog reads (metadata extractors, the migration writer, `DatabaseEngineVerifier`'s engine identification on create/update/test and `HostReadOnlyLoginCheck`'s startup login check) run outside the gate; do not route them through it or loosen the rule for them.

## §1.15 Row-level security context

- `SqlGateRequest` and `GatedSqlRequest` take a required `RowSecurityContext` (`NotApplicable` / `Filtered` / `Denied`); the gate refuses `Denied` (`no_entitlement`) and, while it cannot write the filter into the statement, `Filtered` (`row_security_unrewritable`), whatever the other settings say, and a missing context like `Denied`.
- Every path that runs SQL on a source, on a request or off it, takes the context from `IRowSecurityResolver` right before the gate and never states one itself: only the in-memory join and the save-time checks (`StepSqlSaveCheck`, a Custom SQL rule on contract save), which reach no source's rows, state `NotApplicable`.
- `SqlExecutionPathCoverageTests` pins the resolver's users and every file that creates a context.
- `Beacon:RowSecurity:Enabled` is a deployment lock, off by default, and its validator refuses it at startup while row security cannot be enforced.
