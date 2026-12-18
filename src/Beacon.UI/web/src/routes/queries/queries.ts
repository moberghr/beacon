import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { fetchJson, unwrap } from '@/lib/api';
import { beaconApi, apiResult } from '@/api/client';
import { fetchPagedList, listQueryString } from '@/lib/paging';
import { usePagedList } from '@/lib/usePagedList';
import { ChangeSource, ParameterType, QueryVersionStatus, type DatabaseEngineType } from '@/lib/enums';
import { createSimpleMutation } from '@/lib/mutations';

// ---------- Versions ----------

/** Wire-aligned with `QueryVersionSummary` on the backend; dates arrive as strings. */
export interface QueryVersionSummary {
  id: number;
  versionNumber: number;
  label: string | null;
  status: QueryVersionStatus;
  name: string;
  createdTime: string;
  /** Author's display name or a neutral "User {id}" label; null for the pre-edit baseline snapshot and versions saved before it was recorded. */
  createdByUserName: string | null;
  changeSource: string | null;
  changeReason: string | null;
  stepCount: number;
}

export interface QueryVersionStepSnapshot {
  stepOrder: number;
  sqlValue: string;
  dataSourceId: number;
  dataSourceName: string;
  name: string | null;
  description: string | null;
}

export interface QueryVersionDetail {
  id: number;
  versionNumber: number;
  label: string | null;
  status: QueryVersionStatus;
  name: string;
  description: string | null;
  finalQuery: string | null;
  createdTime: string;
  /** Author's display name or a neutral "User {id}" label; null for the pre-edit baseline snapshot and versions saved before it was recorded. */
  createdByUserName: string | null;
  changeSource: string | null;
  changeReason: string | null;
  steps: QueryVersionStepSnapshot[];
}

/** A query's versions: server-paged, newest first. Pass a URL prefix when it shares a page (the tab). */
export function useQueryVersionsList(queryId: number | undefined, urlPrefix?: string) {
  return usePagedList<QueryVersionSummary>({
    queryKey: ['queries', queryId, 'versions'],
    path: `/beacon/api/queries/${queryId}/versions`,
    defaultSort: { column: 'versionNumber', direction: 'desc' },
    urlPrefix,
    enabled: typeof queryId === 'number' && Number.isFinite(queryId),
  });
}

/**
 * Whether a query with nothing live (no steps, no active version) has its first version waiting for approval: with the
 * approval workflow on a new query runs nothing until then. One small read, made only when `nothingLive`.
 */
export function useFirstVersionPending(queryId: number | undefined, nothingLive: boolean) {
  return useQuery({
    queryKey: ['queries', queryId, 'versions', 'first-pending'],
    queryFn: async () => {
      const page = await fetchPagedList<QueryVersionSummary>(`/beacon/api/queries/${queryId}/versions`, { pageSize: 5 });
      return page.items.some(x => x.status === QueryVersionStatus.PendingApproval);
    },
    enabled: nothingLive && typeof queryId === 'number' && Number.isFinite(queryId),
  });
}

/** What a query whose first version waits for approval says, on its page and in its editor. */
export const FIRST_VERSION_PENDING_MESSAGE =
  "This query's first version is waiting for approval; nothing runs until it is approved.";

export function useQueryVersionDetailQuery(versionId: number | undefined) {
  return useQuery({
    queryKey: ['query-version', versionId],
    queryFn: async () =>
      unwrap<QueryVersionDetail>(await apiResult(beaconApi().GET('/beacon/api/query-versions/{id}', { params: { path: { id: versionId as number } } }))),
    enabled: typeof versionId === 'number' && Number.isFinite(versionId),
  });
}

/** How a step differs between two versions: 0 unchanged, 1 modified, 2 added, 3 removed. */
export type StepDiffType = 0 | 1 | 2 | 3;

export interface QueryVersionStepDiff {
  stepOrder: number;
  diffType: StepDiffType;
  stepA: QueryVersionStepSnapshot | null;
  stepB: QueryVersionStepSnapshot | null;
}

export interface QueryVersionDiff {
  versionA: QueryVersionDetail;
  versionB: QueryVersionDetail;
  nameChanged: boolean;
  descriptionChanged: boolean;
  finalQueryChanged: boolean;
  stepDiffs: QueryVersionStepDiff[];
}

/** Two versions of one query side by side, steps paired by their place in the run; the server refuses versions of different queries. */
export function useQueryVersionDiff(versionIdA: number | undefined, versionIdB: number | undefined) {
  return useQuery({
    queryKey: ['query-version-diff', versionIdA, versionIdB],
    queryFn: async () =>
      unwrap<QueryVersionDiff>(
        await apiResult(beaconApi().GET('/beacon/api/query-versions/diff', { params: { query: { versionIdA: versionIdA as number, versionIdB: versionIdB as number } } })),
      ),
    enabled: typeof versionIdA === 'number' && Number.isFinite(versionIdA) && typeof versionIdB === 'number' && Number.isFinite(versionIdB),
  });
}

export const QUERY_VERSION_STATUS_LABEL: Record<QueryVersionStatus, string> = {
  [QueryVersionStatus.Active]: 'Active',
  [QueryVersionStatus.Archived]: 'Archived',
  [QueryVersionStatus.PendingApproval]: 'Pending approval',
  [QueryVersionStatus.Rejected]: 'Rejected',
  [QueryVersionStatus.Superseded]: 'Superseded',
};

/** Only a version that was live can be restored: a pending, rejected or superseded proposal was never approved. */
export function isRestorable(status: QueryVersionStatus | undefined): boolean {
  return status === QueryVersionStatus.Active || status === QueryVersionStatus.Archived;
}

/** What a restore answers: the new version's number, and whether it waits for approval instead of going live. */
export interface RestoreQueryVersionResult {
  /** The new version's number (named `queryId` on the wire since the first release). */
  queryId: number;
  submittedForApproval: boolean;
  supersededRequests: number;
}

/** The toast for a restore: submitted for approval (and how many pending requests it replaced), or live. */
export function restoreMessage(result: RestoreQueryVersionResult): string {
  if (!result.submittedForApproval) {
    return 'Version restored';
  }

  const replaced = result.supersededRequests ?? 0;
  if (replaced <= 0) {
    return 'Restore submitted for approval';
  }

  return `Restore submitted for approval; it replaces ${replaced} pending request${replaced === 1 ? '' : 's'}`;
}

export function useRestoreQueryVersion(queryId: number | undefined) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, RestoreQueryVersionResult>({
      qc,
      mutationFn: async (versionId) =>
        unwrap<RestoreQueryVersionResult>(await apiResult(beaconApi().POST('/beacon/api/query-versions/{id}/restore', { params: { path: { id: versionId } } }))),
      invalidate: [
        ['query', queryId],
        ['queries', queryId, 'versions'],
        ['approvals'],
      ],
      successMsg: (_, result) => restoreMessage(result),
      errorFallback: 'Restore failed',
    }),
  );
}

// ---------- Query detail ----------

export interface QueryStepParameter {
  name: string;
  type: number;
  description: string | null;
  placeholder: string | null;
}

export interface QueryStep {
  stepId: number;
  stepOrder: number;
  name: string;
  description: string | null;
  sqlValue: string;
  dataSourceId: number;
  dataSourceName: string;
  dataSourceType: number;
  databaseEngineType: number | null;
  databaseEngineDescription: string;
  parameters: QueryStepParameter[];
}

export interface QuerySubscriptionListItem {
  subscriptionId: number;
  createdTime: string;
  name: string;
  subscribers: string;
  cronExpression: string;
}

export interface NotificationStatisticsEntry {
  date: string;
  totalExecutions: number;
  successfulNotifications: number;
  failedExecutions: number;
  successRate: number;
}

export interface ExecutionTimeDataPoint {
  date: string;
  avgExecutionTimeMs: number;
  minExecutionTimeMs: number;
  maxExecutionTimeMs: number;
}

/**
 * Wire-aligned with `Beacon.Core.Services.QueryDetailsData`. Computed
 * properties on the C# side (`isMultiStep`, `isCrossDataSource`,
 * `dataSourceNames`, etc.) are serialized as plain readonly fields.
 */
export interface QueryDetail {
  id: number;
  name: string;
  description: string | null;
  createdTime: string;
  totalExecutions: number;
  sentNotifications: number;
  steps: QueryStep[];
  finalQuery: string | null;
  finalQueryDataSourceId: number | null;
  aiActorId: number | null;
  aiActorName: string | null;
  /** The version the query's stored SQL is live as; null before its first version went live. */
  activeVersionId: number | null;
  isLocked: boolean;
  /** Exposed as the MCP tool `q_<mcpToolName>`. */
  mcpToolEnabled: boolean;
  mcpToolName: string | null;
  mcpToolDescription: string | null;
  /** The approved active version an MCP tool call runs; null when there is none. */
  mcpToolRunnableVersionNumber: number | null;
  /** Why the query cannot be an MCP tool right now; null when it can. */
  mcpToolIssue: string | null;
  subscriptions: QuerySubscriptionListItem[];
  notificationHistory: NotificationStatisticsEntry[];
  avgExecutionTimeMs: number;
  minExecutionTimeMs: number;
  maxExecutionTimeMs: number;
  executionTimeHistory: ExecutionTimeDataPoint[];
  isMultiStep: boolean;
  isCrossDataSource: boolean;
  isCrossDatabase: boolean;
  dataSourceNames: string[];
}

export function useQueryDetailQuery(id: number | undefined) {
  return useQuery({
    queryKey: ['query', id],
    queryFn: async () =>
      unwrap<QueryDetail>(await apiResult(beaconApi().GET('/beacon/api/queries/{id}', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

// ---------- Lock toggle ----------

export interface ToggleQueryLockResult {
  queryId: number;
  isLocked: boolean;
  changedAt: string;
  changedBy: string | null;
}

export function useToggleQueryLock(id: number | undefined) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ lock: boolean; userId?: string | null }, ToggleQueryLockResult>({
      qc,
      mutationFn: async (vars) =>
        unwrap<ToggleQueryLockResult>(await apiResult(beaconApi().POST('/beacon/api/queries/{id}/lock', { params: { path: { id: id as number } }, body: {
          lock: vars.lock,
          userId: vars.userId ?? null,
        } }))),
      invalidate: [['query', id], ['queries']],
      successMsg: (_vars, result) => (result.isLocked ? 'Query locked' : 'Query unlocked'),
      errorFallback: 'Lock toggle failed',
    }),
  );
}

// ---------- MCP tool ----------

export interface SetQueryMcpToolVars {
  enabled: boolean;
  name: string | null;
  description: string | null;
}

export interface SetQueryMcpToolResult {
  queryId: number;
  enabled: boolean;
  name: string | null;
  description: string | null;
  toolName: string | null;
  runnableVersionNumber: number | null;
  issue: string | null;
}

/** Same rule as the server (`SavedQueryToolRules.IsValidName`). */
export const MCP_TOOL_NAME_PATTERN = /^[a-z][a-z0-9_]{2,40}$/;

export function useSetQueryMcpTool(id: number | undefined) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<SetQueryMcpToolVars, SetQueryMcpToolResult>({
      qc,
      mutationFn: async (vars) =>
        unwrap<SetQueryMcpToolResult>(await apiResult(beaconApi().PUT('/beacon/api/queries/{id}/mcp-tool', { params: { path: { id: id as number } }, body: {
          enabled: vars.enabled,
          name: vars.name,
          description: vars.description,
        } }))),
      invalidate: [['query', id]],
      successMsg: (_vars, result) =>
        result.enabled ? `Exposed as MCP tool ${result.toolName}` : 'MCP tool disabled',
      errorFallback: 'Saving the MCP tool failed',
    }),
  );
}

// ---------- Change history ----------

export interface QueryChangeHistoryEntry {
  id: number;
  queryStepId: number;
  queryStepName: string | null;
  queryStepOrder: number;
  aiActorId: number | null;
  aiActorName: string | null;
  aiActorExecutionId: number | null;
  aiActorPlanId: number | null;
  userId: string | null;
  previousSql: string;
  newSql: string;
  changeReason: string | null;
  changeSource: number;
  changedAt: string;
}

/** A query's SQL change history: server-paged, newest first (`changes*` keys in the URL). */
export function useQueryChangeHistoryList(id: number | undefined) {
  return usePagedList<QueryChangeHistoryEntry>({
    queryKey: ['query', id, 'change-history'],
    path: `/beacon/api/queries/${id}/change-history`,
    defaultSort: { column: 'changedAt', direction: 'desc' },
    urlPrefix: 'changes',
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

export const CHANGE_SOURCE_LABEL: Record<number, string> = {
  [ChangeSource.User]: 'user',
  [ChangeSource.AiActor]: 'AI actor',
  [ChangeSource.Import]: 'import',
};

// ---------- Editor: parameter type, save, preview ----------
//
// Wire-aligned with `Beacon.Core.Data.Enums.ParameterType` and the new
// `UpdateQuery` / `ExecuteQueryPreview` / `ExecuteStepPreview` handlers
// added in Phase 3 Batch 5f.

export const PARAMETER_TYPE_LABEL: Record<ParameterType, string> = {
  [ParameterType.Number]: 'Number',
  [ParameterType.DateTime]: 'DateTime',
  [ParameterType.String]: 'String',
};

/**
 * Wire shape sent to PUT /beacon/api/queries/{id}. Mirrors `QueryData` on
 * the backend; only the fields the React editor edits are required, the
 * remainder ride along untouched from the loaded detail.
 */
export interface UpdateQueryStepParameterPayload {
  name: string;
  type: ParameterType;
  description: string | null;
  placeholder: string | null;
}

export interface UpdateQueryStepPayload {
  stepId: number;
  stepOrder: number;
  name: string;
  description: string | null;
  sqlValue: string;
  dataSourceId: number;
  dataSourceName: string;
  dataSourceType: number;
  databaseEngineType: number | null;
  parameters: UpdateQueryStepParameterPayload[];
}

export interface UpdateQueryPayload {
  queryId: number;
  name: string;
  description: string | null;
  steps: UpdateQueryStepPayload[];
  finalQuery: string | null;
  finalQueryDataSourceId: number | null;
  /**
   * The active version the edit was loaded on: a save made on another version than the query's active one is refused
   * (409), so a stale editor never overwrites, or submits over, what went live since.
   */
  baseVersionId?: number | null;
}

export interface UpdateQueryResult {
  queryId: number;
  success: boolean;
  /** Backend outcome message — e.g. "Changes submitted for approval" when the approval workflow intercepts the edit. */
  message?: string | null;
}

/**
 * The target id comes from `payload.queryId` (mutation variables), not from a
 * hook argument — so a freshly created query can be updated in the same render
 * pass without waiting for state to propagate (NewQueryPage save flow).
 */
export function useUpdateQueryMutation() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<UpdateQueryPayload, UpdateQueryResult>({
      qc,
      mutationFn: async (payload) =>
        unwrap<UpdateQueryResult>(await apiResult(beaconApi().PUT('/beacon/api/queries/{id}', { params: { path: { id: payload.queryId } }, body: payload as never }))),
      invalidate: (vars) => [
        ['query', vars.queryId],
        ['queries', vars.queryId, 'versions'],
        ['queries', 'list'],
      ],
      // Prefer the backend message so an approval-intercepted edit reads "Changes submitted for
      // approval" instead of a misleading "Query saved" while the editor reverts to the stored SQL.
      successMsg: (_, data) => data.message || 'Query saved',
      errorFallback: 'Save failed',
      // The query editors show the server's reason in a banner.
      errorToast: false,
    }),
  );
}

// ---------- Preview ----------
//
// Wire-aligned with `Beacon.Core.Models.Queries.QueryStepResult` and
// `QueryExecutionResult`. Rows arrive as `Dictionary<string, object?>` —
// keys are column names, values are JSON primitives or null.

export type PreviewRow = Record<string, unknown>;

/** One step of a preview: its outcome and, for intermediate steps, its first rows. */
export interface QueryPreviewStep {
  stepOrder: number;
  stepName: string;
  dataSourceName: string;
  databaseEngine: string;
  success: boolean;
  errorMessage: string | null;
  executionTimeMs: number;
  totalRows: number;
  previewRows: PreviewRow[];
}

/** One page of a raw query result, read from the database a page at a time. */
export interface QueryResultPage {
  rows: PreviewRow[];
  totalCount: number;
  pageCount: number;
  /** Zero-based. */
  page: number;
  pageSize: number;
  /** False when this query's SQL shape cannot be ordered by a result column. */
  sortable: boolean;
  /** The applied sort (`-column` syntax), or null for the query's own order. */
  sort: string | null;
}

/** The wire shape of both preview endpoints: step summaries plus one page of the result. */
export interface QueryPreviewResult {
  success: boolean;
  errorMessage: string | null;
  totalExecutionTimeMs: number;
  dataSourcesInvolved: string[];
  steps: QueryPreviewStep[];
  /** The paged result: the single step, or the final query of a multi-step query. */
  result: QueryResultPage | null;
}

export interface PreviewPaging {
  /** Zero-based. */
  page?: number;
  pageSize?: number;
  sort?: string;
}

export interface ParameterValueInput {
  name: string;
  value: string;
}

/** The editor's unsaved steps. A preview runs these instead of the stored query, so Run never saves. */
export interface QueryDraftInput {
  steps: UpdateQueryStepPayload[];
  finalQuery: string | null;
}

export function usePreviewStepMutation(id: number | undefined) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<
      { stepOrder: number; parameters?: ParameterValueInput[]; draft?: QueryDraftInput; paging?: PreviewPaging },
      QueryPreviewResult
    >({
      qc,
      mutationFn: vars =>
        fetchJson<QueryPreviewResult>(
          `/beacon/api/queries/${id}/steps/${vars.stepOrder}/preview${listQueryString({ ...vars.paging })}`,
          {
            method: 'POST',
            body: JSON.stringify({ parameters: vars.parameters ?? null, draft: vars.draft ?? null }),
          },
        ),
      errorFallback: 'Step preview failed',
    }),
  );
}

/**
 * Runs the query and returns one page of its result; call again with another page or sort. With a `draft`
 * it runs the editor's unsaved steps instead of the saved query.
 */
export function usePreviewQueryMutation(id: number | undefined) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<(PreviewPaging & { draft?: QueryDraftInput }) | void, QueryPreviewResult>({
      qc,
      mutationFn: vars => {
        const { draft, ...paging } = vars ?? {};
        return fetchJson<QueryPreviewResult>(`/beacon/api/queries/${id}/preview${listQueryString(paging)}`, {
          method: 'POST',
          body: JSON.stringify({ draft: draft ?? null }),
        });
      },
      errorFallback: 'Query preview failed',
    }),
  );
}

// ---------- Queries list ----------

/** One step of a listed query, as `GET /beacon/api/queries` sends it. */
export interface QueryListStep {
  stepId: number;
  stepOrder: number;
  name: string;
  sqlValue: string;
  dataSourceName: string;
  /** Null for a data source that is not a database (an API, CloudWatch, …). */
  databaseEngineType: DatabaseEngineType | null;
}

/** Wire-aligned with `QueryListItem` on the backend; dates arrive as ISO strings. */
export interface QueryListItem {
  queryId: number;
  name: string;
  description: string | null;
  createdTime: string;
  subscriptionsCount: number;
  folderId: number | null;
  folderPath: string | null;
  aiActorId: number | null;
  aiActorName: string | null;
  steps: QueryListStep[];
  /**
   * How each of the newest runs went, oldest first, at most 12: `ok`, `warn` (skipped) or `crit` (failed or timed
   * out). Empty for a query that never ran, or whose runs the caller may not read.
   */
  recentRuns: string[];
  /** Average execution time of those runs in milliseconds; null when there are none. */
  averageExecutionMs: number | null;
  /** When the newest of those runs was recorded (UTC); null when there are none. */
  lastRunTime: string | null;
}

export interface QueriesListParams {
  searchTerm?: string;
  dataSourceId?: number;
  folderId?: number;
  /** Zero-based. */
  page?: number;
  pageSize?: number;
  sort?: string;
}

/** A single fetch of saved queries, e.g. the first 20 matches for a picker. Grids use `useQueriesList`. */
export function useQueriesListQuery(params: QueriesListParams = {}) {
  return useQuery({
    queryKey: ['queries', 'list', params],
    queryFn: () => fetchPagedList<QueryListItem>('/beacon/api/queries', { ...params }),
    placeholderData: keepPreviousData,
  });
}

/** The saved-queries grid: server-paged, newest first, name search in the URL. */
export function useQueriesList() {
  return usePagedList<QueryListItem, { searchTerm: string }>({
    queryKey: ['queries', 'list'],
    path: '/beacon/api/queries',
    filters: { searchTerm: '' },
    defaultSort: { column: 'createdTime', direction: 'desc' },
  });
}

export interface CreateQueryArgs {
  name: string;
  description?: string | null;
}

export function useCreateQuery() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<CreateQueryArgs, { queryId: number }>({
      qc,
      mutationFn: async (args) => {
        const r = await apiResult(beaconApi().POST('/beacon/api/queries', { body: {
          name: args.name,
          description: args.description ?? null,
        } }));
        return { queryId: r.queryId ?? 0 };
      },
      invalidate: [['queries']],
      errorFallback: 'Failed to create query',
      // The new-query page shows the server's reason in a banner.
      errorToast: false,
    }),
  );
}
