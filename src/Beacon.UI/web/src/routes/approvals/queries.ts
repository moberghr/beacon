import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap } from '@/lib/api';
import { beaconApi, apiResult } from '@/api/client';
import { usePagedList } from '@/lib/usePagedList';
import { createSimpleMutation } from '@/lib/mutations';
import { ChangeApprovalKind } from '@/lib/enums';
import type {
  AiProvider,
  ApprovalStatus,
  BedrockAuthMode,
  DatabaseEngineType,
  DataSourceType,
  MigrationMode,
  NotificationType,
} from '@/lib/enums';

// Local strict mirrors of the generated approval DTOs — dates are strings on
// the wire (see `unwrap` docs in @/lib/api).

export interface ApprovalRequestSummary {
  id: number;
  queryId: number;
  queryName: string;
  versionNumber: number;
  status: ApprovalStatus;
  requestedByUserName: string | null;
  createdTime: string;
  changeSummary: string | null;
}

export interface QueryStepParameterSnapshot {
  name: string;
  type: number;
  description: string | null;
  placeholder: string | null;
}

/** One step of a version, as the version recorded it. */
export interface QueryStepSnapshot {
  stepOrder: number;
  sqlValue: string;
  dataSourceId: number;
  dataSourceName: string;
  name: string | null;
  description: string | null;
  parameters: QueryStepParameterSnapshot[];
}

export interface QueryVersionDetail {
  id: number;
  versionNumber: number;
  label: string | null;
  status: number;
  name: string;
  description: string | null;
  finalQuery: string | null;
  createdTime: string;
  /** Author's display name or a neutral "User {id}" label; null when not recorded. */
  createdByUserName: string | null;
  changeSource: string | null;
  changeReason: string | null;
  steps?: QueryStepSnapshot[];
}

/** Wire-aligned with the backend `StepDiffType`. */
export const StepDiffType = {
  Unchanged: 0,
  Modified: 1,
  Added: 2,
  Removed: 3,
} as const;

export type StepDiffType = (typeof StepDiffType)[keyof typeof StepDiffType];

/** One position in the run: the active version's step there (A) and the proposal's (B). */
export interface StepDiff {
  stepOrder: number;
  diffType: StepDiffType;
  stepA: QueryStepSnapshot | null;
  stepB: QueryStepSnapshot | null;
}

export interface QueryVersionDiff {
  versionA: QueryVersionDetail | null;
  versionB: QueryVersionDetail | null;
  nameChanged: boolean;
  descriptionChanged: boolean;
  finalQueryChanged: boolean;
  stepDiffs?: StepDiff[];
}

export interface ApprovalRequestDetail {
  id: number;
  queryId: number;
  queryName: string;
  queryVersionId: number;
  status: ApprovalStatus;
  requestedByUserId: string | null;
  requestedByUserName: string | null;
  reviewedByUserName: string | null;
  reviewedAt: string | null;
  reviewComment: string | null;
  changeSummary: string | null;
  createdTime: string;
  proposedVersion: QueryVersionDetail;
  currentActiveVersion: QueryVersionDetail | null;
  autoDiff: QueryVersionDiff | null;
  /** The proposed content's hash: an approval sends it back, so it applies exactly what was shown. */
  contentHash?: string | null;
  /** The caller requested this change. */
  isOwnRequest?: boolean;
  /** Pending, and the caller may approve it (the server decides again on approval). */
  mayApprove?: boolean;
  /** Why the caller cannot approve this pending request; null when they may, or when it is not pending. */
  approveBlockedReason?: string | null;
  /** Pending, and the query's active version is no longer the one the change was made on. */
  isStale?: boolean;
}

const PENDING_KEY = ['approvals', 'pending'] as const;
const DETAIL_KEY = (id: number | undefined) => ['approvals', 'detail', id] as const;

/** Pending approval requests: server-paged, newest first. */
export function usePendingApprovalsList() {
  return usePagedList<ApprovalRequestSummary>({
    queryKey: PENDING_KEY,
    path: '/beacon/api/approvals/pending',
    defaultSort: { column: 'createdTime', direction: 'desc' },
  });
}

export function useApprovalDetailQuery(id: number | undefined) {
  return useQuery({
    queryKey: DETAIL_KEY(id),
    queryFn: async () =>
      unwrap<ApprovalRequestDetail>(await apiResult(beaconApi().GET('/beacon/api/approvals/{id}', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

interface ApprovalActionArgs {
  id: number;
  comment: string | null;
}

interface ApproveArgs extends ApprovalActionArgs {
  /** The content hash of the detail the reviewer was shown: the approval applies exactly that content. */
  expectedContentHash: string | null;
}

export function useApproveQueryChange() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<ApproveArgs, unknown>({
      qc,
      mutationFn: ({ id, comment, expectedContentHash }) =>
        apiResult(beaconApi().POST('/beacon/api/approvals/{id}/approve', { params: { path: { id } }, body: { comment: comment ?? null, expectedContentHash } })),
      // Approving moves the query's live steps to the proposal.
      invalidate: [['approvals'], ['query'], ['queries']],
      errorFallback: 'Approve query change failed',
    }),
  );
}

export function useRejectQueryChange() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<ApprovalActionArgs, unknown>({
      qc,
      mutationFn: ({ id, comment }) =>
        apiResult(beaconApi().POST('/beacon/api/approvals/{id}/reject', { params: { path: { id } }, body: { comment: comment ?? null } })),
      invalidate: [['approvals']],
      errorFallback: 'Reject query change failed',
    }),
  );
}

// --- changes of migration jobs, Custom SQL rules, recipients, data-source connections and the LLM connection --------

/**
 * A pending change of a migration job, a data contract's Custom SQL rules, a recipient, a data source's connection or the
 * LLM connection, as listed.
 */
export interface ChangeApprovalSummary {
  id: number;
  kind: ChangeApprovalKind;
  resourceId: number;
  resourceName: string;
  status: ApprovalStatus;
  requestedByUserName: string | null;
  createdTime: string;
  changeSummary: string | null;
}

/** What a migration job does when it runs: the definition an approval covers. */
export interface MigrationJobDefinitionView {
  sourceDataSourceId: number;
  sourceDataSourceName: string | null;
  queryText: string;
  destinationDataSourceId: number;
  destinationDataSourceName: string | null;
  destinationTable: string;
  mode: MigrationMode;
  transformationScript: string | null;
}

export interface CustomSqlRuleView {
  name: string;
  sql: string;
  /** The rule waits for this change's approval (new, or its SQL or data source changed). */
  awaitsApproval: boolean;
}

export interface CustomSqlRulesView {
  dataSourceId: number;
  dataSourceName: string | null;
  rules: CustomSqlRuleView[];
}

/** A custom header's name and a short keyed fingerprint of its value (never the value). */
export interface RecipientHeaderView {
  name: string;
  fingerprint: string;
}

/**
 * Where a recipient delivers, as a reviewer is shown it: its type, what identifies its destination (the host, Slack's
 * workspace and webhook ids, a Teams workflow's id) with everything else masked, its header names with a fingerprint of
 * each value, and a fingerprint of the whole definition. Equal fingerprints mean equal values; they reveal nothing else.
 */
export interface RecipientDestinationView {
  notificationType: NotificationType;
  destination: string;
  headerNames: string[];
  headers?: RecipientHeaderView[];
  /** The fingerprint of the whole definition (type, destination and headers); null when it cannot be read. */
  fingerprint?: string | null;
  /** The stored destination or headers could not be decrypted, so nothing of them is shown. */
  unreadable?: boolean;
}

/**
 * A data source's connection, as a reviewer is shown it: the host, port, database and login it connects with, and the
 * names (never the values) of the other settings the change sets or changes. Never a secret.
 */
export interface DataSourceConnectionView {
  name: string;
  dataSourceType: DataSourceType;
  databaseEngineType: DatabaseEngineType | null;
  host: string | null;
  port: number | null;
  database: string | null;
  /** The user name it signs in with, or its authentication mode when it has none. */
  login: string | null;
  /** The names of the settings the change sets or changes (every setting of a new source). */
  changedSettings: string[];
  /**
   * Its connector cannot show the connection setting by setting: the whole connection, secrets included, is shown only as
   * its fingerprint, and approving it needs a comment.
   */
  secretOnlyDefinition: boolean;
  /** A short keyed fingerprint of the whole definition, to compare out of band. */
  fingerprint: string | null;
  /** The connection authenticates the server over TLS. */
  authenticatesServer: boolean;
  /** The engine itself refuses writes in Beacon's read-only session. */
  databaseReadOnlyEnforced: boolean;
  /** The change points the source at another engine, host, port or database. */
  isTargetChange: boolean;
}

/** A credential of the LLM connection: its name and a fingerprint of its value (never the value). */
export interface LlmCredentialView {
  name: string;
  fingerprint: string;
}

/**
 * The stored LLM connection, as a reviewer is shown it: the provider, the endpoint's scheme and host with a fingerprint of
 * the whole endpoint, the region, the authentication mode, the models and a fingerprint of each credential.
 */
export interface LlmConnectionView {
  /** Nothing was stored: the host's configuration was in use, so no value is shown. */
  fromHostConfiguration: boolean;
  provider: AiProvider | null;
  /** Scheme, host and port only: the path and query show only in the endpoint's fingerprint. */
  endpoint: string | null;
  endpointFingerprint: string | null;
  region: string | null;
  bedrockAuthMode: BedrockAuthMode;
  model: string | null;
  fastModel: string | null;
  /** The fingerprint of the stored connection the change was made from. */
  basedOn: string | null;
  credentials: LlmCredentialView[];
}

/** The grant of the Admin role a reviewer is shown: ids and the role's name only. */
export interface AdminRoleGrantView {
  userId: number;
  roleId: number;
  roleName: string;
}

/** A project a data source under review is linked to now. */
export interface ChangeApprovalProject {
  id: number;
  name: string;
}

/**
 * The last decision on a governed resource's change, shown with the resource while it waits for approval and no request
 * of it is pending: a rejection (change it and save again; a migration job is deleted and created again) or a request a
 * newer save replaced, with the reviewer's comment.
 */
export interface ChangeApprovalOutcome {
  requestId: number;
  status: ApprovalStatus;
  comment: string | null;
  decidedAt: string | null;
}

export interface ChangeApprovalDetail {
  id: number;
  kind: ChangeApprovalKind;
  resourceId: number;
  resourceName: string;
  /** The resource still exists: a deleted one's change can be rejected, not approved. */
  resourceExists: boolean;
  status: ApprovalStatus;
  requestedByUserName: string | null;
  reviewedByUserName: string | null;
  reviewedAt: string | null;
  reviewComment: string | null;
  changeSummary: string | null;
  createdTime: string;
  previousMigrationJob: MigrationJobDefinitionView | null;
  proposedMigrationJob: MigrationJobDefinitionView | null;
  previousCustomSqlRules: CustomSqlRulesView | null;
  proposedCustomSqlRules: CustomSqlRulesView | null;
  previousRecipientDestination: RecipientDestinationView | null;
  proposedRecipientDestination: RecipientDestinationView | null;
  /** The source's connection before the change; null for a source the change creates. */
  previousDataSourceConnection?: DataSourceConnectionView | null;
  proposedDataSourceConnection?: DataSourceConnectionView | null;
  /** The LLM connection the change was made from. */
  previousLlmConnection?: LlmConnectionView | null;
  proposedLlmConnection?: LlmConnectionView | null;
  /** The Admin role grant a request of that kind proposes. */
  proposedAdminRoleGrant?: AdminRoleGrantView | null;
  /** A data source's projects now (links are not part of the change); empty for every other kind. */
  currentProjects?: ChangeApprovalProject[];
  /** The hash of what this detail shows as proposed: an approval sends it back, so it applies exactly what was shown. */
  payloadHash: string;
  isOwnRequest: boolean;
  /** Pending, and the caller may approve it (the server decides again on approval). */
  mayApprove: boolean;
  /** Why the caller cannot approve this pending request; null when they may, or when it is not pending. */
  approveBlockedReason: string | null;
  /** Pending, and the resource no longer holds the definition it proposes (or no longer exists). */
  isStale: boolean;
  /**
   * A recipient change whose before and after look the same (type, destination as shown, header names) while the
   * fingerprints differ: the change lies in a part the mask hides, such as a token or a header value.
   */
  changeHiddenByMask?: boolean;
  /** Approving requires a comment: what changed cannot be seen, so the reviewer records how they checked it. */
  commentRequiredToApprove?: boolean;
}

/** What each kind of change is called. */
export const CHANGE_KIND_LABEL: Record<ChangeApprovalKind, string> = {
  [ChangeApprovalKind.MigrationJob]: 'Migration job',
  [ChangeApprovalKind.CustomSqlRules]: 'Custom SQL rules',
  [ChangeApprovalKind.RecipientDestination]: 'Recipient',
  [ChangeApprovalKind.DataSourceConnection]: 'Data source',
  [ChangeApprovalKind.LlmConnection]: 'LLM connection',
  [ChangeApprovalKind.AdminRoleGrant]: 'Admin role grant',
};

const CHANGES_KEY = ['approvals', 'changes'] as const;
const CHANGE_DETAIL_KEY = (id: number | undefined) => ['approvals', 'changes', 'detail', id] as const;

/** Pending changes of one kind: server-paged, newest first. */
export function useChangeApprovalsList(kind: ChangeApprovalKind, enabled = true) {
  return usePagedList<ChangeApprovalSummary>({
    queryKey: [...CHANGES_KEY, kind],
    path: '/beacon/api/approvals/changes',
    fixedParams: { kind },
    defaultSort: { column: 'createdTime', direction: 'desc' },
    enabled,
  });
}

export function useChangeApprovalDetailQuery(id: number | undefined) {
  return useQuery({
    queryKey: CHANGE_DETAIL_KEY(id),
    queryFn: async () =>
      unwrap<ChangeApprovalDetail>(await apiResult(beaconApi().GET('/beacon/api/approvals/changes/{id}', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

interface ChangeApproveArgs extends ApprovalActionArgs {
  /** The payload hash of the detail the reviewer was shown: the approval applies exactly that. */
  expectedPayloadHash: string | null;
}

// A decision changes what the governed pages show (awaiting badges, the run and delivery state, the held data sources
// and the LLM connection in use).
const GOVERNED_KEYS = [
  ['approvals'],
  ['migration-jobs'],
  ['recipients'],
  ['data-quality'],
  ['subscriptions'],
  ['data-sources'],
  ['admin-settings'],
  ['users'],
];

export function useApproveChange() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<ChangeApproveArgs, unknown>({
      qc,
      mutationFn: ({ id, comment, expectedPayloadHash }) =>
        apiResult(beaconApi().POST('/beacon/api/approvals/changes/{id}/approve', { params: { path: { id } }, body: { comment: comment ?? null, expectedPayloadHash } })),
      invalidate: GOVERNED_KEYS,
      errorFallback: 'Approve change failed',
    }),
  );
}

export function useRejectChange() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<ApprovalActionArgs, unknown>({
      qc,
      mutationFn: ({ id, comment }) => apiResult(beaconApi().POST('/beacon/api/approvals/changes/{id}/reject', { params: { path: { id } }, body: { comment: comment ?? null } })),
      invalidate: GOVERNED_KEYS,
      errorFallback: 'Reject change failed',
    }),
  );
}
