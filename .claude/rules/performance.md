---
paths:
  - "src/Beacon.AI/**"
  - "src/Beacon.AI.*/**"
  - "src/Beacon.Core/{Services,HostData,Worker}/**"
  - "src/Beacon.Core/Handlers/{AdminSettings,McpSettings,Metadata,DataSources}/**"
  - "src/Beacon.MCP/Services/**"
  - "src/Beacon.SampleProject/**"
  - "src/Beacon.Api/BeaconHostTimeouts.cs"
---

# Performance

> §6.x — Async, caching, rate limiting. Loads when you open AI, service, settings or host code.

§6.1 **All LLM calls go through `LlmRequestQueue`.**
- It enforces `MaxConcurrentRequests` (resized live when an Admin saves the settings: `LlmProviderManager.UpdateConfiguration` calls `LlmRequestQueue.UpdateLimits`)
- and, only while `RateLimitsEnabled` is on, per-minute request/token buckets (`LlmRateLimiter`: an attempt reserves one request + its token estimate before it waits for a slot and holds it while waiting; never-sent attempts refund on every exit path; tokens settle with every reported category (input, cache read, cache write, output) once the response reports input or cached tokens, and the estimate stands when it reports neither; a streamed completion (`EnqueueStreamAsync`) follows the same rules, holds its slot until the stream ends or is left, is retried only before its first update, and when cancelled, abandoned, failed or completed without usage figures settles at its prompt estimate plus the text received (a completed one is also returned with those tokens and their cost, marked `UsageEstimated`: `LlmStreamUsage`); tool definitions, tool results and finished tool calls count in those estimates (a call cut off part-way does not), and a request that uses tools is refused before it waits when the provider takes none (`LlmToolsNotSupportedException`); waits are served in arrival order per lane, an interactive request may pass background ones, and background draws a bucket only down to 25 % so interactive keeps a reserve);
- `MonthlyBudget` is recorded, not enforced.
- Changing the concurrency, per-minute limits or their enforcement is Admin-only, and only an Admin's save writes or applies them (`IAppSettingsService.SaveSettingsAsync(..., saveLimits: false, ...)` for anyone else: no limit row written, `UpdateConfiguration(settings, applyLimits: false)`);
- stored limits replace the host-configured ones, also at startup without a stored provider (`StoredSettingsApplier` → `ILlmConfigurationUpdater.UpdateLimits`), and only when they were stored (`AppSettingsData.LlmLimitsStored`).
- NEVER call a provider (the OpenAI / Azure OpenAI / Claude HTTP providers, the Bedrock SDK client) directly from a handler or service — go through the queue.

§6.2 **`IMemoryCache` is the standard for hot, rarely-changing reads.** Used for MCP settings, metadata, and app settings.
- Cache invalidation happens on the corresponding write handler — keep that pairing intact.
- Other replicas converge through `StoredSettingsConvergence` (the highest `AppSettingHistory` id is the stamp, checked at most every 60 s on the next settings read; a moved stamp drops the cached admin/MCP settings and re-applies the stored base URL and LLM configuration), so every settings write must keep writing its history rows.
- Beacon shares the host's cache: every key goes through `BeaconCacheEntries.Key` (`beacon:` prefix) and every entry gets `Size = 1` (`BeaconCacheEntries.For`), pinned by a source-scan test.
- The ask path's stored catalog (tables, columns, descriptions, stored samples) is cached in `CatalogSnapshotCache` (Core, its own `MemoryCache` held to 64 MiB of approximate bytes — names, descriptions and stored samples, a snapshot over a quarter of that is not cached — 15 min, keyed by project and data source, read only after the live link check; samples screened per call; the invalidation is in-process only, so another instance serves its snapshot, cleared samples and descriptions included, until it expires):
- every write that changes a source's stored catalog calls `ICatalogSnapshotCache.Invalidate(dataSourceId)` after its save — `DatabaseMetadataService` refresh, `HostDataSourceSynchronizer`, `DataSourceService.EvictMetadata` and its API endpoint import, `ApplyDocumentationPatchHandler`, `SetDataSourceMigrationWritesHandler`. A new catalog writer adds the call.
- Value-grounding probes (`ValueGroundingService`) keep a 5 s timeout each, counted from the probe's start, under a 15 s safety cap per question; they run one at a time in the call's own slot, and beside it only on further `MaxConcurrentQueriesPerKey` slots taken from `McpQueryConcurrencyLimiter` (`IProbeConcurrencyLeases`, at most 3 together).

§6.3 **Kestrel timeouts are tuned for AI workloads.** Keep-alive and request-header timeouts are 5 minutes. `HttpClient` default timeout is also 5 minutes.
- Hosts set all three with `builder.ConfigureBeaconTimeouts()` (`BeaconHostTimeouts` in `Beacon.Api`; host-wide settings, so Beacon never applies them on its own).
- Do not lower these without checking what depends on a long-running request.

§6.4 **Warp polling is 1 second (`opt.PollingInterval`); automatic retry is disabled** — the host does NOT call `opt.AddRetry()`, so failed jobs stay failed. Failures are investigated, not retried blindly.
- If you add a job that legitimately needs retries, configure it on that job (`[Retry(MaxRetries = n)]`), not globally.
- Every Warp job declares `[Timeout]` and, where two runs must not overlap, a static-key `[Mutex]` (enforced by `opt.AddConcurrency()` / `opt.AddTimeout()`; pinned by `WarpJobBoundsTests`),
- and the boot-time Warp migration and recurring-job registration run under `BootCancellation` (stop signal plus a 10-minute ceiling).
- Worker count is capped (`opt.WorkerCount = min(2×ProcessorCount, 20)`) to protect the Npgsql pool.

§6.5 **Cross-source joins materialize into in-memory SQLite** — see §5.14. Don't try to JOIN across connectors at the SQL layer.
