---
paths:
  - "src/Beacon.Core/Services/Retention/**"
  - "src/Beacon.Core/Configuration/RetentionOptions.cs"
  - "src/Beacon.Core/Data/Interceptors/**"
  - "src/Beacon.Core/Data/Entities/**"
  - "src/Beacon.Api/RetentionStartupNote.cs"
---

# Retention and the content lock

> §1.16 in detail.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.16 Stores, windows and the lock

- `McpRetentionDenyList` classifies every string property of every `Mcp*` entity and of every content store outside MCP (`ContentStores`: `QueryExecutionHistory`, `Notification`, `ManualQueryExecutionLog`, `AiActorExecution`, `AiActorConversation`, `MigrationExecutionHistory`, `ProjectDocumentUpload` (left alone by the lock while it is encrypted, cleared by the content expiry), `ProjectKnowledgeSuggestion`; the reflection test fails on an unclassified one), and `ContentRetentionInterceptor` strips their content under the global content lock.
- Row retention is one job, `IDataRetentionService`
  - (`Beacon:Retention`: `Days` `0` = keep forever by default — an upgrade never deletes data; 90 recommended, per-target `Targets:{name}`, `ContentDays` off by default, `Locked` refuses keep-forever windows and caps the learning-signal retention),
  - over the registered `IRetentionTarget`s (`TryAddEnumerable`; batched deletes that keep rows still referenced, and each subscription's newest non-skipped run — the trigger's baseline);
  - content is cleared first (error text becomes its class), and each step gets its share of the run's 50-minute budget (`RetentionOptions.RunBudgetMinutes`; a spent share continues next run).
- The content lock reaches the non-MCP stores only through the global decision: their rows carry no single project, except `ProjectKnowledgeSuggestion`, which follows its own project's decision.
- `Locked` also requires `Days` and leaves out only `RetentionLock.ExemptStores` (governance and configuration, incl. the query step change history); the MCP audit keeps its own purge (forever by default, 365 recommended); `RetentionStartupNote` logs one Information while no window is set.
- The security audit trail is never a retention target: only its own verified purge deletes events (§1.7).
