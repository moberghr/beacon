import { useMutation, useQuery, useQueryClient, type QueryClient, type QueryKey } from '@tanstack/react-query';
import { toast } from 'sonner';
import { describeError, httpErrorInfo, unwrap } from '@/lib/api';
import { beaconApi, apiResult } from '@/api/client';
import type { GetMcpCallerConfigurationResult, GetMcpCallerGrantsResult } from '@/api/generated/beacon-api';
import { usePagedList } from '@/lib/usePagedList';
import { fetchPagedList } from '@/lib/paging';
import { GroundingRecheckKind, McpDocPatchStatus, McpDocPatchTarget, McpPatternStatus, McpPatternType } from '@/lib/enums';
import { createSimpleMutation } from '@/lib/mutations';

/**
 * What a review answers when what was reviewed changed meanwhile (`409`: a pattern's content, a candidate's rating or SQL):
 * the decision was not made, and the list is read again.
 */
export const CHANGED_SINCE_REVIEWED = 'This changed since you reviewed it — reload and review again.';

/** True for the `409` a review gets when the pattern or candidate changed since the reviewer saw it. */
export function isChangedSinceReviewed(err: unknown): boolean {
  return httpErrorInfo(err)?.status === 409;
}

/** Reports a failed review once: a `409` as {@link CHANGED_SINCE_REVIEWED} (and reads `reload` again), anything else with the server's reason. */
function reportReviewError(qc: QueryClient, err: unknown, fallback: string, reload: QueryKey[]) {
  if (isChangedSinceReviewed(err)) {
    toast.error(CHANGED_SINCE_REVIEWED);
    for (const key of reload) {
      void qc.invalidateQueries({ queryKey: key });
    }
    return;
  }
  toast.error(describeError(err, fallback));
}

export const PATTERN_STATUS_LABEL: Record<number, string> = {
  [McpPatternStatus.Pending]: 'Pending',
  [McpPatternStatus.Approved]: 'Approved',
  [McpPatternStatus.Rejected]: 'Rejected',
  [McpPatternStatus.AutoApproved]: 'Auto-approved',
  [McpPatternStatus.NeedsEvidence]: 'Needs evidence',
};

/**
 * The statuses a reviewer may set on a learned pattern — the server refuses any other (`400`); auto-approval and
 * "needs evidence" are the learning job's. Each is offered unless the pattern already has it.
 */
export const PATTERN_REVIEW_ACTIONS: { status: McpPatternStatus; label: string; done: string }[] = [
  { status: McpPatternStatus.Approved, label: 'Approve', done: 'Pattern approved.' },
  { status: McpPatternStatus.Rejected, label: 'Reject', done: 'Pattern rejected.' },
  { status: McpPatternStatus.Pending, label: 'Back to pending', done: 'Pattern set back to pending.' },
];

/** Why a pattern's review actions are not offered: reviewing needs Curate (the project admin role) in its project. */
export const PATTERN_CURATE_REASON = 'Only a project admin of its project (or an Admin) reviews a pattern.';

export const PATCH_TARGET_LABEL: Record<number, string> = {
  [McpDocPatchTarget.ColumnDescription]: 'Column description',
  [McpDocPatchTarget.TableDescription]: 'Table description',
  [McpDocPatchTarget.DocumentationSection]: 'Documentation section',
};

/**
 * Why a patch's apply/reject are not offered. A section patch changes its project's documentation; a description patch
 * changes the data source's shared metadata, which every project linking the source is grounded on.
 */
export function patchCurateReason(targetType: number): string {
  return targetType === McpDocPatchTarget.DocumentationSection
    ? 'Only a project admin of its project (or an Admin) applies or rejects this patch.'
    : 'Only a project admin of every project linking its data source, a DataSourceAdmin or an Admin applies or rejects this patch.';
}

export const PATTERN_TYPE_LABEL: Record<number, string> = {
  [McpPatternType.CommonQuery]: 'Common query',
  [McpPatternType.ColumnClarification]: 'Column clarification',
  [McpPatternType.JoinPattern]: 'Join pattern',
  [McpPatternType.SchemaCorrection]: 'Schema correction',
  [McpPatternType.BusinessTermMapping]: 'Business term mapping',
  [McpPatternType.DocumentationGap]: 'Documentation gap',
};

export const PATCH_STATUS_LABEL: Record<number, string> = {
  [McpDocPatchStatus.Proposed]: 'Proposed',
  [McpDocPatchStatus.Applied]: 'Applied',
  [McpDocPatchStatus.Rejected]: 'Rejected',
};

/**
 * The global settings the page edits. The server's row has more (self-consistency, retrieval, exemplar and grounding
 * budgets…): a save spreads everything it loaded, so the settings the page does not show go back as they were read.
 */
export interface McpSettingsData {
  askSystemPrompt: string | null;
  globalInstruction: string | null;
  getContextDescription: string | null;
  queryDescription: string | null;
  getDocumentationDescription: string | null;
  askDescription: string | null;
  searchDescription: string | null;
  maxRowLimit: number;
  enforceReadOnly: boolean;
  enablePiiDetection: boolean;
  customPiiPatterns: string[];
  enableSampleValueCollection: boolean;
  enableValueGrounding: boolean;
  enableLearning: boolean;
  learningAutoApproveThreshold: number;
  learningInjectionBudgetChars: number;
  learningSignalRetentionDays: number;
  retainQueryContent: boolean;
  statementTimeoutSeconds: number;
  maxResultBytes: number;
  maxExplainCost: number | null;
  maxConcurrentQueriesPerKey: number;
  allowExplicitFeedbackContent: boolean;
}

/**
 * Per-project overrides. Every member is nullable: `null` (or absent) means "inherit
 * the global value". Mirrors the server DTO field-for-field so a save can round-trip
 * overrides the settings page does not edit without clearing them.
 */
export interface McpProjectSettingsData {
  maxRowLimit?: number | null;
  enforceReadOnly?: boolean | null;
  enablePiiDetection?: boolean | null;
  customPiiPatterns?: string[] | null;
  enableSampleValueCollection?: boolean | null;
  enableLearning?: boolean | null;
  learningAutoApproveThreshold?: number | null;
  learningInjectionBudgetChars?: number | null;
  learningSignalRetentionDays?: number | null;
  enableSelfConsistency?: boolean | null;
  selfConsistencyCandidateCount?: number | null;
  enableEvalJudge?: boolean | null;
  enableSemanticRetrieval?: boolean | null;
  exemplarTopK?: number | null;
  enableReplayVerification?: boolean | null;
  learningReplayMinFlips?: number | null;
  enableContextualRetrieval?: boolean | null;
  docChunkWindowSentences?: number | null;
  docChunkOverlapSentences?: number | null;
  glossaryTopK?: number | null;
  docChunkTopK?: number | null;
  enableGoldenExemplars?: boolean | null;
  goldenExemplarTopK?: number | null;
  goldenExemplarBudgetChars?: number | null;
  enableValueGrounding?: boolean | null;
  valueGroundingMaxProbes?: number | null;
  enableSemanticLint?: boolean | null;
  selfConsistencyMinTables?: number | null;
  retainQueryContent?: boolean | null;
  statementTimeoutSeconds?: number | null;
  maxResultBytes?: number | null;
  maxExplainCost?: number | null;
  maxConcurrentQueriesPerKey?: number | null;
  allowExplicitFeedbackContent?: boolean | null;
}

/**
 * The global GET: the resolved settings every MCP consumer reads (locks and ceilings applied), the row as stored (what the
 * page edits and sends back, so a value above a ceiling or under a lock survives a save) and which fields a lock or a
 * ceiling decides.
 */
export interface GetMcpSettingsResult extends McpSettingsData {
  stored: McpSettingsData;
  /** Field names (PascalCase, as the server reports them) pinned by a `Beacon:Mcp` deployment lock. */
  lockedFields: string[];
  /** Field names whose stored value a `Beacon:Mcp:Ceilings` value lowers. */
  clampedFields: string[];
}

export interface GetMcpProjectSettingsResult {
  projectId: number;
  overrides: McpProjectSettingsData;
  effective: McpSettingsData;
  /** Field names (PascalCase, as the server reports them) pinned by a `Beacon:Mcp` deployment lock. */
  lockedFields: string[];
  /** Field names whose effective value was clamped down to a `Beacon:Mcp:Ceilings` value. */
  clampedFields: string[];
}

export interface LearnedPatternEntry {
  id: number;
  projectId: number;
  dataSourceId: number;
  schemaName: string;
  tableName: string;
  columnName: string | null;
  patternType: number;
  patternContent: string;
  exampleQuestion: string | null;
  exampleSql: string | null;
  signalCount: number;
  confidence: number;
  status: number;
  createdTime: string;
  lastRefreshedAt: string | null;
  /** Who last set the review status (display name or "User {id}"); null when no person reviewed it. */
  reviewedByName: string | null;
  reviewedAt: string | null;
  /** Whether the caller may approve, reject or reset the pattern (the project admin role in its project). */
  canCurate: boolean;
  /** SHA-256 of what a reviewer decides on (content, example question, example SQL); a review sends it back. */
  contentHash: string;
  /** True when prompts leave the example SQL out (a comment that cannot be removed, or characters that do not show). */
  exampleSqlWithheld?: boolean;
  /** True when prompts leave the example question out (characters that do not show). */
  exampleQuestionWithheld?: boolean;
}

export interface DocumentationPatchEntry {
  id: number;
  projectId: number;
  dataSourceId: number;
  targetType: number;
  targetIdentifier: string;
  currentContent: string | null;
  proposedContent: string;
  reasoning: string;
  supportingSignalCount: number;
  status: number;
  createdTime: string;
  /** When the patch was applied or rejected. */
  appliedAt: string | null;
  /** Who applied or rejected the patch (display name or "User {id}"). */
  appliedByName: string | null;
  /** Whether the caller may apply or reject the patch (see `patchCurateReason`). */
  canCurate: boolean;
}

/** `GET /eval/golden/candidates` (Admin): an answer rated correct that no golden case was promoted from yet. */
export interface GoldenCandidateItem {
  signalId: number;
  projectId: number;
  dataSourceId: number;
  question: string;
  /** The SQL a promotion starts from; the promotion checks it again and stores it without comments. */
  sql: string;
  isUserCorrected: boolean;
  feedbackNote: string | null;
  askedByUserId: number | null;
  askedByName: string | null;
  ratedByUserId: number | null;
  ratedByName: string | null;
  createdTime: string;
  /** SHA-256 of `sql`; a promotion sends it back as what the Admin reviewed. */
  sqlHash: string;
}

/** `McpUserVerdict.Correct` on the wire. */
export const VERDICT_CORRECT = 1;

/** `McpFeedbackReason` on the wire, as shown. */
export const FEEDBACK_REASON_LABEL: Record<number, string> = {
  1: 'Wrong table',
  2: 'Wrong column',
  3: 'Wrong join',
  4: 'Wrong filter',
  5: 'Wrong aggregation',
  6: 'Wrong time range',
  7: 'Misunderstood question',
  8: 'Other',
};

/** `GET /eval/feedback` (Admin): an answer a caller rated, correct or incorrect. */
export interface QueryFeedbackItem {
  signalId: number;
  projectId: number | null;
  projectName: string | null;
  dataSourceId: number | null;
  tool: string;
  /** Empty when the project does not retain query content. */
  question: string;
  /** 1 correct, 2 incorrect. */
  verdict: number;
  reason: number | null;
  note: string | null;
  answerSql: string | null;
  /** The corrected SQL the rater sent, as stored; null when none was kept. */
  correctedSql: string | null;
  fromCurator: boolean;
  promoted: boolean;
  askedByUserId: number | null;
  askedByName: string | null;
  ratedByUserId: number | null;
  ratedByName: string | null;
  createdTime: string;
}

/** `GET /eval/golden` (Admin): a golden case, with who promoted and who last edited it (null: not recorded). */
export interface GoldenCaseItem {
  id: number;
  projectId: number;
  dataSourceId: number;
  question: string;
  goldSql: string;
  sourceSignalId: number | null;
  isActive: boolean;
  notes: string | null;
  createdTime: string;
  promotedByUserId: number | null;
  promotedByName: string | null;
  modifiedByUserId: number | null;
  modifiedByName: string | null;
  /** True when prompts leave the case out: its gold SQL cannot be shown without comments, or holds hidden characters. */
  goldSqlWithheld?: boolean;
  /** True when prompts leave the case out: its question holds characters that do not show. */
  questionWithheld?: boolean;
}

/** Why prompts leave a golden case out, one reason per refused part; empty when they use it. */
export function goldenWithheldReasons(goldenCase: Pick<GoldenCaseItem, 'goldSqlWithheld' | 'questionWithheld'>): string[] {
  const reasons: string[] = [];
  if (goldenCase.goldSqlWithheld) {
    reasons.push('Its gold SQL holds a comment that cannot be removed safely, or characters that do not show on screen.');
  }
  if (goldenCase.questionWithheld) {
    reasons.push('Its question holds characters that do not show on screen.');
  }
  return reasons;
}

/** Why prompts leave a pattern's example out (the lesson itself stays), one reason per refused part. */
export function patternWithheldReasons(
  pattern: Pick<LearnedPatternEntry, 'exampleSqlWithheld' | 'exampleQuestionWithheld'>,
): string[] {
  const reasons: string[] = [];
  if (pattern.exampleSqlWithheld) {
    reasons.push('Its example SQL holds a comment that cannot be removed safely, or characters that do not show on screen.');
  }
  if (pattern.exampleQuestionWithheld) {
    reasons.push('Its example question holds characters that do not show on screen.');
  }
  return reasons;
}

/** What a grounding recheck row is: a golden case or a learned pattern. */
export const RECHECK_KIND_LABEL: Record<number, string> = {
  [GroundingRecheckKind.GoldenCase]: 'Golden case',
  [GroundingRecheckKind.LearnedPattern]: 'Learned pattern',
};

/** `GET /eval/grounding/recheck` (Admin): a golden case or learned pattern today's checks refuse, as stored. */
export interface GroundingRecheckItem {
  kind: number;
  id: number;
  dataSourceId: number;
  question: string | null;
  sql: string | null;
  /** Why the question is refused; null when it passes. */
  questionRefusal: string | null;
  /** Why the SQL is refused; null when it passes. */
  sqlRefusal: string | null;
  /** A golden case's promoting user; null for a pattern, and for a case promoted before Beacon recorded it. */
  promotedByUserId: number | null;
  /** A pattern's status (Approved or Auto-approved); null for a golden case. */
  patternStatus: number | null;
  /** A pattern's content hash, which "back to pending" sends back; null for a golden case. */
  contentHash: string | null;
}

export interface RecheckGroundingResult {
  projectId: number;
  goldenCasesChecked: number;
  patternsChecked: number;
  refused: GroundingRecheckItem[];
}

/** `POST /eval/golden/promote`: the case created — or, when the signal was promoted already, that case. */
export interface PromoteSignalToGoldenResult {
  evalCaseId: number;
  alreadyPromoted: boolean;
}

export interface ProblemTableEntry {
  tablesUsed: string;
  totalQueries: number;
  errorCount: number;
  errorRate: number;
}

export interface LearningStatsResult {
  totalSignals: number;
  signals7d: number;
  signals30d: number;
  successRate: number;
  patternsApproved: number;
  patternsPending: number;
  patternsRejected: number;
  patchesApplied: number;
  patchesProposed: number;
  problemTables: ProblemTableEntry[];
}

export interface McpToolsResult {
  toolNames: string[];
}

export interface RunMcpToolResult {
  text: string;
  isError: boolean;
}


export const MCP_SETTINGS_KEY = ['mcp', 'settings'] as const;
export const MCP_DEPLOYMENT_LOCKS_KEY = ['mcp', 'settings', 'locks'] as const;
export const MCP_CALLER_CONFIGURATION_KEY = ['mcp', 'settings', 'callers'] as const;
export const MCP_CALLER_GRANTS_KEY = ['mcp', 'settings', 'callers', 'grants'] as const;
export const mcpProjectSettingsKey = (projectId: number) =>
  ['mcp', 'project-settings', projectId] as const;
export const MCP_TOOLS_KEY = ['mcp', 'tools'] as const;
export const MCP_LEARNING_STATS_KEY = ['mcp', 'learning-stats'] as const;
export const MCP_PATTERNS_KEY = ['mcp', 'patterns'] as const;
export const MCP_PATCHES_KEY = ['mcp', 'patches'] as const;
export const GOLDEN_CANDIDATES_KEY = ['eval', 'golden', 'candidates'] as const;
export const QUERY_FEEDBACK_KEY = ['eval', 'feedback'] as const;
export const GOLDEN_CASES_KEY = ['eval', 'golden', 'cases'] as const;
export const GROUNDING_RECHECK_KEY = ['eval', 'grounding', 'recheck'] as const;

export function useMcpSettings() {
  return useQuery({
    queryKey: MCP_SETTINGS_KEY,
    queryFn: async () => unwrap<GetMcpSettingsResult>(await apiResult(beaconApi().GET('/beacon/api/mcp/settings'))),
  });
}

/** An active deployment lock (`Beacon:Mcp`) and the setting it pins, both as the server names them. */
export interface McpDeploymentLock {
  /** e.g. `RetainQueryContent`. */
  fieldName: string;
  /** e.g. `ForceNoContentRetention`, or `Audit:RequireContent`. */
  lockName: string;
}

export interface McpDeploymentLocks {
  /** The settings the deployment pins, as server field names (e.g. 'EnforceReadOnly'). */
  lockedFields: string[];
  /** Each active lock and the setting it pins. */
  locks: McpDeploymentLock[];
}

/** The settings the deployment pins (Beacon:Mcp locks) and the locks that pin them. */
export function useMcpDeploymentLocks() {
  return useQuery({
    queryKey: MCP_DEPLOYMENT_LOCKS_KEY,
    queryFn: async (): Promise<McpDeploymentLocks> => {
      const result = unwrap<{ lockedFields: string[]; locks?: McpDeploymentLock[] }>(await apiResult(beaconApi().GET('/beacon/api/mcp/settings/locks')));
      return { lockedFields: result.lockedFields, locks: result.locks ?? [] };
    },
  });
}

export interface McpCallerConfiguration {
  /** False when the host registered its own caller mapper: these settings then decide nothing. */
  inEffect: boolean;
  bearerEnabled: boolean;
  issuers: string[];
  audiences: string[];
  allowedTenants: string[];
  /** The OpenID Connect provider whose users are the callers instead of Entra's; null for Entra. */
  oidc: {
    authority: string;
    requiredScopes: string[];
    allowedClientIds: string[];
    allowAnyClient: boolean;
    subjectClaim: string;
    rolesClaim: string | null;
    groupsClaim: string | null;
  } | null;
  users: {
    enabled: boolean;
    requiredRoles: string[];
    requiredGroups: string[];
    allowAnyTenantUser: boolean;
    projectIds: number[];
    groupProjects: { key: string; projectIds: number[] }[];
    accessMappings: { key: string; globalRole: string | null; projects: { projectId: string; role: string }[] }[];
    /** 'Off', 'Additive' or 'Managed'. */
    manageMembership: string;
    scope: string;
    autoProvision: boolean;
    defaultRoleName: string;
    hostClaimMappings: { key: string; claimTypes: string[] }[];
  };
  systems: {
    name: string;
    clientId: string | null;
    objectId: string | null;
    projectIds: number[];
    scope: string;
    hostClaimTypes: string[];
  }[];
}

/** Who may call MCP with a bearer token, as the deployment configured it (Beacon:Mcp:Callers). Read only. */
export function useMcpCallerConfiguration() {
  return useQuery({
    queryKey: MCP_CALLER_CONFIGURATION_KEY,
    queryFn: async (): Promise<McpCallerConfiguration> => {
      const result = unwrap<GetMcpCallerConfigurationResult>(await apiResult(beaconApi().GET('/beacon/api/mcp/settings/callers')));
      const users = result.users ?? {};
      return {
        inEffect: result.inEffect ?? false,
        bearerEnabled: result.bearerEnabled ?? false,
        issuers: result.issuers ?? [],
        audiences: result.audiences ?? [],
        allowedTenants: result.allowedTenants ?? [],
        oidc: result.oidc
          ? {
              authority: result.oidc.authority ?? '',
              requiredScopes: result.oidc.requiredScopes ?? [],
              allowedClientIds: result.oidc.allowedClientIds ?? [],
              allowAnyClient: result.oidc.allowAnyClient ?? false,
              subjectClaim: result.oidc.subjectClaim ?? '',
              rolesClaim: result.oidc.rolesClaim ?? null,
              groupsClaim: result.oidc.groupsClaim ?? null,
            }
          : null,
        users: {
          enabled: users.enabled ?? false,
          requiredRoles: users.requiredRoles ?? [],
          requiredGroups: users.requiredGroups ?? [],
          allowAnyTenantUser: users.allowAnyTenantUser ?? false,
          projectIds: users.projectIds ?? [],
          groupProjects: (users.groupProjects ?? []).map(x => ({ key: x.key, projectIds: x.projectIds ?? [] })),
          accessMappings: (users.accessMappings ?? []).map(x => ({
            key: x.key,
            globalRole: x.globalRole ?? null,
            projects: (x.projects ?? []).map(y => ({ projectId: y.projectId, role: y.role })),
          })),
          manageMembership: users.manageMembership ?? 'Off',
          scope: users.scope ?? '',
          autoProvision: users.autoProvision ?? false,
          defaultRoleName: users.defaultRoleName ?? '',
          hostClaimMappings: (users.hostClaimMappings ?? []).map(x => ({ key: x.key, claimTypes: x.claimTypes ?? [] })),
        },
        systems: (result.systems ?? []).map(x => ({
          name: x.name ?? '',
          clientId: x.clientId ?? null,
          objectId: x.objectId ?? null,
          projectIds: x.projectIds ?? [],
          scope: x.scope ?? '',
          hostClaimTypes: x.hostClaimTypes ?? [],
        })),
      };
    },
  });
}

/** Projects an app role or group gives its holders. */
export interface McpGroupProjectsGrant {
  key: string;
  projectIds: number[];
}

/** The global role and project roles an app role or group gives its holders (Viewer or Editor). */
export interface McpAccessMappingGrant {
  key: string;
  globalRole: string | null;
  projects: { projectId: number; role: string }[];
}

export interface McpCallerGrantSet {
  groupProjects: McpGroupProjectsGrant[];
  accessMappings: McpAccessMappingGrant[];
}

export interface McpCallerGrants {
  /** True for an Admin: only an Admin saves the stored grants. */
  canEdit: boolean;
  /** 'Off', 'Additive' or 'Managed'. While Off, access mappings write nothing. */
  manageMembership: string;
  /** Set by the deployment; read only. */
  configured: McpCallerGrantSet;
  /** Stored in Beacon; they add to the configured ones. */
  stored: McpCallerGrantSet;
  /** Stored entries Beacon could not read: they grant nothing and are not listed. */
  unreadableEntries: number;
  /** Moves with every save; a save sends it back so one made on outdated grants is refused. */
  version: number;
}

function toGrantSet(set: GetMcpCallerGrantsResult['configured']): McpCallerGrantSet {
  return {
    groupProjects: (set?.groupProjects ?? []).map(x => ({ key: x.key, projectIds: x.projectIds ?? [] })),
    accessMappings: (set?.accessMappings ?? []).map(x => ({
      key: x.key,
      globalRole: x.globalRole ?? null,
      projects: (x.projects ?? []).map(y => ({ projectId: Number(y.projectId), role: y.role })),
    })),
  };
}

/** The project grants of MCP user callers: the deployment's (read only) and the ones stored in Beacon. */
export function useMcpCallerGrants() {
  return useQuery({
    queryKey: MCP_CALLER_GRANTS_KEY,
    queryFn: async (): Promise<McpCallerGrants> => {
      const result = unwrap<GetMcpCallerGrantsResult>(await apiResult(beaconApi().GET('/beacon/api/mcp/settings/callers/grants')));
      // A save replaces the stored grants as a whole: an answer without them must never read as "nothing stored".
      if (!result.stored || !result.configured) {
        throw new Error('The caller grants answer is incomplete.');
      }
      return {
        unreadableEntries: result.unreadableEntries ?? 0,
        version: result.version ?? 0,
        canEdit: result.canEdit ?? false,
        manageMembership: result.manageMembership ?? 'Off',
        configured: toGrantSet(result.configured),
        stored: toGrantSet(result.stored),
      };
    },
  });
}

/** Replaces the stored grants as a whole. Admin only; the server refuses anyone else. */
export function useUpdateMcpCallerGrants() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<McpCallerGrantSet & { expectedVersion: number }, void>({
      qc,
      mutationFn: grants =>
        apiResult(
          beaconApi().PUT('/beacon/api/mcp/settings/callers/grants', {
            body: {
              expectedVersion: grants.expectedVersion,
              groupProjects: grants.groupProjects,
              accessMappings: grants.accessMappings.map(x => ({
                key: x.key,
                globalRole: x.globalRole,
                projects: x.projects.map(y => ({ projectId: String(y.projectId), role: y.role })),
              })),
            },
          }),
        ),
      invalidate: [MCP_CALLER_GRANTS_KEY],
      successMsg: 'Caller grants saved',
      errorFallback: 'Saving the caller grants failed',
    }),
  );
}

export function useUpdateMcpSettings() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<McpSettingsData, void>({
      qc,
      mutationFn: (data) => apiResult(beaconApi().PUT('/beacon/api/mcp/settings', { body: { data } as never })),
      invalidate: [MCP_SETTINGS_KEY],
      errorFallback: 'Update MCP settings failed',
    }),
  );
}

export function useMcpProjectSettings(projectId: number | undefined) {
  return useQuery({
    queryKey: mcpProjectSettingsKey(projectId ?? 0),
    queryFn: async () =>
      unwrap<GetMcpProjectSettingsResult>(
        await apiResult(beaconApi().GET('/beacon/api/mcp/projects/{projectId}/settings', { params: { path: { projectId: projectId as number } } })),
      ),
    enabled: typeof projectId === 'number' && Number.isFinite(projectId),
  });
}

export function useUpdateMcpProjectSettings() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ projectId: number; data: McpProjectSettingsData }, void>({
      qc,
      mutationFn: (vars) =>
        apiResult(beaconApi().PUT('/beacon/api/mcp/projects/{projectId}/settings', { params: { path: { projectId: vars.projectId } }, body: { data: vars.data } as never })),
      // The effective values on every scope can change with one project write; the
      // global row itself does not, so only the project key is invalidated.
      invalidate: (vars) => [mcpProjectSettingsKey(vars.projectId)],
      errorFallback: 'Update project MCP settings failed',
    }),
  );
}

export function useMcpTools() {
  return useQuery({
    queryKey: MCP_TOOLS_KEY,
    queryFn: async () => unwrap<McpToolsResult>(await apiResult(beaconApi().GET('/beacon/api/mcp/tools'))),
  });
}

export function useRunMcpTool() {
  return useMutation({
    mutationFn: async (vars: {
      toolName: string;
      projectId: number;
      arguments: Record<string, unknown>;
    }) => unwrap<RunMcpToolResult>(await apiResult(beaconApi().POST('/beacon/api/mcp/tools/run', { body: vars as never }))),
  });
}

export function useLearningStats() {
  return useQuery({
    queryKey: MCP_LEARNING_STATS_KEY,
    queryFn: async () =>
      unwrap<LearningStatsResult>(await apiResult(beaconApi().GET('/beacon/api/mcp/learning-stats'))),
  });
}

/** Learned patterns: server-paged, most confident first; status and type filters in the URL (`patterns*`). */
export function useLearnedPatternsList() {
  return usePagedList<LearnedPatternEntry, { status: string; patternType: string }>({
    queryKey: MCP_PATTERNS_KEY,
    path: '/beacon/api/mcp/learned-patterns',
    filters: { status: '', patternType: '' },
    urlPrefix: 'patterns',
  });
}

/** Documentation patches: server-paged, best supported first (`patches*` in the URL). */
export function useDocumentationPatchesList(enabled = true) {
  return usePagedList<DocumentationPatchEntry>({
    enabled,
    queryKey: MCP_PATCHES_KEY,
    path: '/beacon/api/mcp/documentation-patches',
    urlPrefix: 'patches',
  });
}

/** Reviews a pattern: sends the content hash the reviewer saw (`contentHash`); the server answers 409 when it changed. */
export function useUpdatePatternStatus() {
  const qc = useQueryClient();
  return useMutation({
    ...createSimpleMutation<{ patternId: number; newStatus: number; reviewedContentHash: string }, void>({
      qc,
      mutationFn: (vars) =>
        apiResult(beaconApi().PUT('/beacon/api/mcp/learned-patterns/{id}/status', { params: { path: { id: vars.patternId } }, body: {
          newStatus: vars.newStatus,
          reviewedContentHash: vars.reviewedContentHash,
        } })),
      invalidate: [MCP_PATTERNS_KEY, MCP_LEARNING_STATS_KEY, GROUNDING_RECHECK_KEY],
      errorFallback: 'Update pattern status failed',
    }),
    onError: (err: unknown) =>
      reportReviewError(qc, err, 'Update pattern status failed', [MCP_PATTERNS_KEY, GROUNDING_RECHECK_KEY]),
  });
}

export function useApplyPatch() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, void>({
      qc,
      mutationFn: (id) => apiResult(beaconApi().POST('/beacon/api/mcp/documentation-patches/{id}/apply', { params: { path: { id } } })),
      invalidate: [MCP_PATCHES_KEY, MCP_LEARNING_STATS_KEY],
      errorFallback: 'Apply patch failed',
    }),
  );
}

export function useRejectPatch() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, void>({
      qc,
      mutationFn: (id) => apiResult(beaconApi().POST('/beacon/api/mcp/documentation-patches/{id}/reject', { params: { path: { id } } })),
      invalidate: [MCP_PATCHES_KEY, MCP_LEARNING_STATS_KEY],
      errorFallback: 'Reject patch failed',
    }),
  );
}

/** Golden candidates (Admin): server-paged, newest first, optionally one project (`candidates*` in the URL). */
export function useGoldenCandidatesList(enabled: boolean) {
  return usePagedList<GoldenCandidateItem, { projectId: string }>({
    queryKey: GOLDEN_CANDIDATES_KEY,
    path: '/beacon/api/eval/golden/candidates',
    filters: { projectId: '' },
    urlPrefix: 'candidates',
    enabled,
  });
}

/** Rated answers (Admin): server-paged, newest first, optionally one project and one verdict (`feedback*` in the URL). */
export function useQueryFeedbackList(enabled: boolean) {
  return usePagedList<QueryFeedbackItem, { projectId: string; verdict: string }>({
    queryKey: QUERY_FEEDBACK_KEY,
    path: '/beacon/api/eval/feedback',
    filters: { projectId: '', verdict: '' },
    urlPrefix: 'feedback',
    enabled,
  });
}

/** A project's golden cases (Admin): server-paged, newest first. Only read once a project is chosen (`cases*` in the URL). */
export function useGoldenCasesList(projectId: number | null) {
  return usePagedList<GoldenCaseItem>({
    queryKey: [...GOLDEN_CASES_KEY, 'list', projectId],
    path: '/beacon/api/eval/golden/paged',
    fixedParams: { projectId },
    urlPrefix: 'cases',
    enabled: projectId !== null,
  });
}

/** One golden case of a project (Admin), read by id: a promotion's case may be on no loaded page. */
export function useGoldenCase(projectId: number, caseId: number) {
  return useQuery({
    queryKey: [...GOLDEN_CASES_KEY, 'one', projectId, caseId],
    queryFn: async () => {
      const page = await fetchPagedList<GoldenCaseItem>('/beacon/api/eval/golden/paged', {
        projectId,
        id: caseId,
        pageSize: 1,
      });
      return page.items[0] ?? null;
    },
  });
}

/**
 * Promotes a candidate (Admin), sending the SQL hash the Admin reviewed (`sqlHash`): 409 when the candidate changed since.
 * Idempotent: a signal already promoted answers with its case (`alreadyPromoted`).
 */
export function usePromoteCandidate() {
  const qc = useQueryClient();
  return useMutation({
    ...createSimpleMutation<{ signalId: number; reviewedSqlHash: string }, PromoteSignalToGoldenResult>({
      qc,
      mutationFn: async ({ signalId, reviewedSqlHash }) =>
        unwrap<PromoteSignalToGoldenResult>(
          await apiResult(beaconApi().POST('/beacon/api/eval/golden/promote', { body: { signalId, reviewedSqlHash, notes: null } })),
        ),
      invalidate: [GOLDEN_CANDIDATES_KEY, GOLDEN_CASES_KEY],
      errorFallback: 'Promote failed',
    }),
    onError: (err: unknown) => reportReviewError(qc, err, 'Promote failed', [GOLDEN_CANDIDATES_KEY]),
  });
}

/**
 * Deactivates a golden case (Admin): prompts stop using it; it stays listed, and can be edited. The other fields are
 * left as they are.
 */
export function useDeactivateGoldenCase() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, void>({
      qc,
      mutationFn: (id) => apiResult(beaconApi().PUT('/beacon/api/eval/golden/{id}', { params: { path: { id } }, body: { question: null, goldSql: null, isActive: false, notes: null } })),
      invalidate: [GOLDEN_CASES_KEY, GROUNDING_RECHECK_KEY],
      successMsg: (id) => `Golden case #${id} deactivated.`,
      errorFallback: 'Deactivate golden case failed',
    }),
  );
}

/**
 * The grounding recheck of one project (Admin): its active golden cases and approved learned patterns checked against
 * today's grounding checks, and the ones refused, with the reasons. Read only once `run` is set (an Admin asks for it);
 * it changes nothing.
 */
export function useGroundingRecheck(projectId: number | null, run: boolean) {
  return useQuery({
    queryKey: [...GROUNDING_RECHECK_KEY, projectId],
    queryFn: async () =>
      unwrap<RecheckGroundingResult>(await apiResult(beaconApi().GET('/beacon/api/eval/grounding/recheck', { params: { query: { projectId: projectId as number } } }))),
    enabled: projectId !== null && run,
    refetchOnWindowFocus: false,
  });
}

export function describeMcpError(err: unknown, fallback: string): string {
  return describeError(err, fallback);
}
