import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { beaconApi, apiResult } from '@/api/client';
import { ApiError, describeError, fetchJson, unwrap } from '@/lib/api';
import { beaconFetch } from '@/lib/csrf';
import { useBackgroundTaskStatus } from '@/lib/useBackgroundTask';
import type { BackgroundTaskStatus, BackgroundTaskTicket } from '@/api/generated/beacon-api';
import { BackgroundTaskState, type DocumentAudience, type DocumentIndexingState, KnowledgeSourceType, KnowledgeSuggestionKind, ProjectMemberSource, ProjectMembershipManagement, ProjectRole, type WebsiteReadMode } from '@/lib/enums';
import { fetchPagedList } from '@/lib/paging';
import { usePagedList } from '@/lib/usePagedList';
import { createSimpleMutation } from '@/lib/mutations';

// Local strict mirrors of the loose generated DTOs (see `unwrap` in
// '@/lib/api'). Dates are strings on the wire.

export interface ProjectSummaryEntry {
  id: number;
  name: string;
  description: string | null;
  dataSourceCount: number;
  repositoryCount: number;
  qualityScore: number | null;
  lastScanStatus: string | null;
  lastScanAt: string | null;
  createdAt: string;
  /** Restricted: members and Admins only. */
  requiresMembership: boolean;
  /** The caller's effective role in the project; null when it has none. */
  myRole: ProjectRole | null;
  memberCount: number;
}

export interface ProjectDataSourceEntry {
  id: number;
  name: string;
  type: string;
  tableCount: number;
  qualityScore: number | null;
}

export interface ProjectRepositoryEntry {
  id: number;
  name: string;
  url: string;
  scanStatus: string | null;
  lastScanAt: string | null;
  referenceCount: number;
  hasAccessToken: boolean;
  /** The last scan completed but hit a limit (files, file size or time): the references are incomplete. */
  partialScan?: boolean;
  /** Why the last scan was partial; empty for a full scan. */
  partialScanReasons?: string[];
}

export interface ProjectDetailEntry {
  id: number;
  name: string;
  description: string | null;
  totalTables: number;
  qualityScore: number | null;
  codeReferenceCount: number;
  lastScanAt: string | null;
  dataSources: ProjectDataSourceEntry[];
  repositories: ProjectRepositoryEntry[];
  hasDocumentation: boolean;
  requiresMembership: boolean;
  myRole: ProjectRole | null;
  /** The caller may manage members and link data sources, and Beacon (not the host) manages membership. */
  canManageMembers: boolean;
  /** For a caller who manages members: the project's data sources another open project also links. */
  openlyReachableDataSourceIds: number[];
  /** For an Admin: every other live project linking any of this project's data sources (empty for anyone else). */
  sharedSourceProjects: SharedSourceProjectEntry[];
  /**
   * For an Admin: per data source another live project links too, the guardrails that apply to it — the strictest of
   * the linking projects' settings — and the project that sets each (empty for anyone else).
   */
  sharedSourceGuardrails: SharedSourceGuardrailsEntry[];
  /** Who manages project memberships in this deployment: Beacon, the host, or nobody (membership unavailable). */
  membershipManagement: ProjectMembershipManagement;
}

/** A data source of the project that other live projects link too, and the guardrails that apply to it. */
export interface SharedSourceGuardrailsEntry {
  dataSourceId: number;
  dataSourceName: string;
  guardrails: SharedSourceGuardrail[];
}

/**
 * One guardrail of a shared data source: `setting` is the MCP setting's name (`enforceReadOnly`, `maxRowLimit`, …),
 * `value` its effective value as text, and the project the one that sets it (this project when it already holds it).
 */
export interface SharedSourceGuardrail {
  setting: string;
  value: string;
  projectId: number;
  projectName: string;
}

/** Another live project that links some of this project's data sources, and who administers it. */
export interface SharedSourceProjectEntry {
  projectId: number;
  name: string;
  requiresMembership: boolean;
  sharedDataSourceIds: number[];
  /** Its active project admins: display names, or "User {id}" for one without a display name. */
  projectAdminNames: string[];
}

export interface GetProjectDetailResult {
  project: ProjectDetailEntry | null;
}

export interface ProjectDocSectionEntry {
  id: number;
  sectionType: number;
  title: string;
  content: string;
  sortOrder: number;
  /** When a person last edited the section; null for generated text. Regenerating keeps an edited (curated) section. */
  editedTime?: string | null;
}

export interface ProjectDocumentationDetailEntry {
  id: number;
  generatedAt: string;
  generatedByModel: string;
  dataSourcesAnalyzed: number;
  tablesAnalyzed: number;
  codeReferencesAnalyzed: number;
  inputTokens: number;
  outputTokens: number;
  estimatedCost: number;
  generationDuration: string;
  sections: ProjectDocSectionEntry[];
}

export interface ProjectDocumentationHistoryEntry {
  id: number;
  generatedAt: string;
  generatedByModel: string;
  tablesAnalyzed: number;
  sectionsCount: number;
  totalTokens: number;
  estimatedCost: number;
}

export interface GetProjectDocumentationResult {
  latest: ProjectDocumentationDetailEntry | null;
  history: ProjectDocumentationHistoryEntry[];
  /** Whether the caller may edit the sections: Curate in the project (its project admin role, or an Admin). */
  canCurate?: boolean;
}

/** The projects grid: server-paged, newest first, name search in the URL. */
export function useProjectsList() {
  return usePagedList<ProjectSummaryEntry, { search: string }>({
    queryKey: ['projects'],
    path: '/beacon/api/projects',
    filters: { search: '' },
    defaultSort: { column: 'createdAt', direction: 'desc' },
  });
}

/** The only project, when exactly one exists (for pages that pre-select it); a two-row request. */
export function useSoleProject() {
  return useQuery({
    queryKey: ['projects', 'sole'],
    queryFn: async () => {
      const page = await fetchPagedList<ProjectSummaryEntry>('/beacon/api/projects', { pageSize: 2 });
      return page.totalCount === 1 ? page.items[0] : null;
    },
  });
}

export function useProjectDetailQuery(id: number | undefined) {
  return useQuery({
    queryKey: ['projects', id],
    queryFn: async () => unwrap<GetProjectDetailResult>(await apiResult(beaconApi().GET('/beacon/api/projects/{id}', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

export function useProjectDocumentationQuery(id: number | undefined) {
  return useQuery({
    queryKey: ['projects', id, 'documentation'],
    queryFn: async () => unwrap<GetProjectDocumentationResult>(await apiResult(beaconApi().GET('/beacon/api/projects/{id}/documentation', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

/**
 * A document imported into the project, without its content: shipped by the host application (`ExposeDocs`) or synced
 * from a knowledge source. The knowledge source fields are null for a host document.
 */
export interface ImportedDocumentSummaryEntry {
  id: number;
  sourceKey: string;
  path: string;
  title: string;
  importedTime: string;
  knowledgeSourceId?: number | null;
  /** The page's link as the source gave it: text from an external system, rendered only when it is an https URL. */
  sourceUrl?: string | null;
  sourceVersion?: string | null;
  sourceModifiedTime?: string | null;
  /** Whether search finds the document by meaning yet. */
  indexing?: DocumentIndexingState | null;
}

export interface ImportedDocumentContentEntry extends ImportedDocumentSummaryEntry {
  content: string;
  frontmatterJson: string | null;
}

/** The host-imported documents of a project, listed without their content. */
export function useImportedDocumentsQuery(id: number | undefined) {
  return useQuery({
    queryKey: ['projects', id, 'imported-documents'],
    queryFn: async () =>
      unwrap<{ documents: ImportedDocumentSummaryEntry[] }>(await apiResult(beaconApi().GET('/beacon/api/projects/{id}/imported-documents', { params: { path: { id: id as number } } })))
        .documents,
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

/** One host-imported document with its content, read when it is opened. */
export function useImportedDocumentQuery(projectId: number, documentId: number) {
  return useQuery({
    queryKey: ['projects', projectId, 'imported-documents', documentId],
    queryFn: async () =>
      unwrap<{ document: ImportedDocumentContentEntry }>(await apiResult(beaconApi().GET('/beacon/api/projects/{id}/imported-documents/{documentId}', { params: { path: { id: projectId, documentId } } })))
        .document,
  });
}

export function useUpdateRepositoryToken() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ repoId: number; accessToken: string | null }, unknown>({
      qc,
      mutationFn: ({ repoId, accessToken }) => apiResult(beaconApi().PUT('/beacon/api/projects/repositories/{id}/token', { params: { path: { id: repoId } }, body: { accessToken } })),
      invalidate: [['projects']],
      errorFallback: 'Update repository token failed',
    }),
  );
}

export function useUpdateDocumentationSection() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ sectionId: number; content: string; projectId: number }, unknown>({
      qc,
      mutationFn: ({ sectionId, content }) => apiResult(beaconApi().PUT('/beacon/api/projects/documentation-sections/{id}', { params: { path: { id: sectionId } }, body: { content } })),
      invalidate: (vars) => [['projects', vars.projectId, 'documentation']],
      errorFallback: 'Update documentation section failed',
    }),
  );
}

/**
 * Starts the regeneration of a project's documentation as a background task (202 with its ticket). Its progress is
 * followed with useProjectDocumentationGenerationStatus; the 5.0 route (generateProjectDocumentation) stays for API callers.
 */
export function useStartProjectDocumentationGeneration() {
  return useMutation({
    mutationFn: async (projectId: number) =>
      unwrap<BackgroundTaskTicket>(await apiResult(beaconApi().POST('/beacon/api/projects/{id}/documentation-generations', { params: { path: { id: projectId } } }))),
  });
}

export function useProjectDocumentationGenerationStatus(projectId: number, ticket: BackgroundTaskTicket | null) {
  return useBackgroundTaskStatus(['projects', projectId, 'documentation-generation'] as const, ticket, async (taskId) =>
    unwrap<BackgroundTaskStatus>(await apiResult(beaconApi().GET('/beacon/api/projects/{id}/documentation-generations/{taskId}', { params: { path: { id: projectId, taskId } } }))),
  );
}

/** What the LLM made of an instruction for one section: the section's text is not changed until the caller saves it. */
export function useInstructDocumentationSection() {
  return useMutation({
    mutationFn: async ({ sectionId, instruction }: { sectionId: number; instruction: string }) =>
      unwrap<{ updatedContent: string }>(await apiResult(beaconApi().POST('/beacon/api/projects/documentation-sections/{id}/instruct', { params: { path: { id: sectionId } }, body: { instruction } })))
        .updatedContent,
    onError: (err) => toast.error(describeError(err, 'The instruction could not be applied')),
  });
}

/** The file name a Content-Disposition header names, or null. */
export function fileNameOf(disposition: string | null): string | null {
  if (disposition == null) {
    return null;
  }
  const encoded = /filename\*=UTF-8''([^;]+)/i.exec(disposition);
  if (encoded != null) {
    try {
      return decodeURIComponent(encoded[1]);
    } catch {
      // Fall through to the plain name.
    }
  }
  const plain = /filename="?([^";]+)"?/i.exec(disposition);

  return plain != null ? plain[1] : null;
}

/** Downloads one generated documentation as a Markdown or HTML file (the generated client discards the body). */
export async function downloadProjectDocumentation(documentationId: number, asHtml: boolean): Promise<string> {
  const response = await beaconFetch(`/beacon/api/projects/documentation/${documentationId}/export?asHtml=${asHtml}`);
  if (!response.ok) {
    throw new ApiError(response.status, await response.text().catch(() => ''));
  }
  const blob = await response.blob();
  const name =
    fileNameOf(response.headers.get('Content-Disposition')) ?? (asHtml ? 'documentation.html' : 'documentation.md');
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(url);

  return name;
}

// ---------- Project access: members, data-source links, restriction ----------

export const PROJECT_ROLE_LABEL: Record<ProjectRole, string> = {
  [ProjectRole.Viewer]: 'Viewer',
  [ProjectRole.Editor]: 'Editor',
  [ProjectRole.ProjectAdmin]: 'Project admin',
};

export interface ProjectMemberEntry {
  userId: number;
  displayName: string;
  role: ProjectRole;
  /** False for a disabled or archived user: the row grants nothing until removed. */
  isActive: boolean;
  addedAt: string;
  modifiedAt: string | null;
  /**
   * False when the caller may not change this membership's role: only an Admin may, or the identity provider manages
   * it (`source`).
   */
  canChange: boolean;
  /** Where the row came from: added by hand, or by an identity provider access mapping. */
  source?: ProjectMemberSource;
  /** False when the membership cannot be removed here; `canChange` decides when the server does not say. */
  canRemove?: boolean;
  /**
   * True for a membership an identity provider access mapping still gives, when the caller is an Admin: it may be removed
   * anyway, and the user's next call may add it back while the mapping applies.
   */
  canForceRemove?: boolean;
}

export interface MemberCandidate {
  userId: number;
  displayName: string;
  isMember: boolean;
  /** False when the caller may not add this user or change their membership (only an Admin may). */
  canAdd: boolean;
}

/**
 * How a user is named to other users: their display name, or "User {id}" without one. The server already sends this
 * label; the fallback only covers a blank one. Never a user name, e-mail or external id.
 */
export function userLabel(userId: number, displayName: string | null | undefined): string {
  return displayName?.trim() ? displayName : `User ${userId}`;
}

/** The server needs at least this many characters before it searches for users (by display name). */
export const MEMBER_SEARCH_MIN_LENGTH = 2;

const membersKey = (projectId: number) => ['projects', projectId, 'members'] as const;

/** A project's members: server-paged, by display name. Only for callers who manage members. */
export function useProjectMembers(projectId: number) {
  return usePagedList<ProjectMemberEntry>({
    queryKey: membersKey(projectId),
    path: `/beacon/api/projects/${projectId}/members`,
    urlPrefix: 'members',
  });
}

/** Users to add, matching `search` (at least two characters; the server returns a short list). */
export function useMemberCandidates(projectId: number, search: string) {
  const term = search.trim();
  return useQuery({
    queryKey: ['projects', projectId, 'member-candidates', term],
    queryFn: () =>
      fetchJson<{ candidates: MemberCandidate[] }>(
        `/beacon/api/projects/${projectId}/member-candidates?search=${encodeURIComponent(term)}`,
      ),
    enabled: term.length >= MEMBER_SEARCH_MIN_LENGTH,
    retry: false,
  });
}

/** Adds a member or changes a member's role. */
export function useSetProjectMember(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ userId: number; role: ProjectRole }, unknown>({
      qc,
      mutationFn: ({ userId, role }) =>
        fetchJson(`/beacon/api/projects/${projectId}/members/${userId}`, {
          method: 'PUT',
          body: JSON.stringify({ role }),
        }),
      invalidate: [membersKey(projectId), ['projects', projectId, 'member-candidates'], ['projects']],
      successMsg: 'Member saved',
      errorFallback: 'Saving the member failed',
    }),
  );
}

/**
 * Removes a member. `force` removes a membership an identity provider access mapping still gives (an Admin's alone); the
 * user's next call may add it back while the mapping applies.
 */
export function useRemoveProjectMember(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ userId: number; force?: boolean }, unknown>({
      qc,
      mutationFn: ({ userId, force }) =>
        fetchJson(`/beacon/api/projects/${projectId}/members/${userId}${force ? '?force=true' : ''}`, {
          method: 'DELETE',
        }),
      invalidate: [membersKey(projectId), ['projects']],
      successMsg: 'Member removed',
      errorFallback: 'Removing the member failed',
    }),
  );
}

/** Restricts (members and Admins only) or opens a project. Admin only. */
export function useSetProjectAccess(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<boolean, unknown>({
      qc,
      mutationFn: (requiresMembership) =>
        fetchJson(`/beacon/api/projects/${projectId}/access`, {
          method: 'PUT',
          body: JSON.stringify({ requiresMembership }),
        }),
      invalidate: [['projects']],
      successMsg: (requiresMembership) => (requiresMembership ? 'Project restricted' : 'Project opened'),
      errorFallback: 'Changing project access failed',
    }),
  );
}

/**
 * Removes a data source's link to a project. Admin only. A refusal (409: the links changed concurrently, or a host's
 * data source the host links) refreshes the projects as well, so the page shows the links as they are now.
 */
export function useUnlinkProjectDataSource() {
  const qc = useQueryClient();
  const options = createSimpleMutation<{ projectId: number; dataSourceId: number }, unknown>({
    qc,
    mutationFn: ({ projectId, dataSourceId }) =>
      fetchJson(`/beacon/api/projects/${projectId}/data-sources/${dataSourceId}`, { method: 'DELETE' }),
    invalidate: [['projects'], ['data-sources']],
    successMsg: 'Data source unlinked',
    errorFallback: 'Unlinking the data source failed',
  });
  return useMutation({
    ...options,
    onError: (...args) => {
      options.onError?.(...args);
      void qc.invalidateQueries({ queryKey: ['projects'] });
    },
  });
}

/** Links data sources into a project. */
export function useLinkProjectDataSources(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number[], unknown>({
      qc,
      mutationFn: (dataSourceIds) =>
        fetchJson(`/beacon/api/projects/${projectId}/data-sources`, {
          method: 'POST',
          body: JSON.stringify({ dataSourceIds }),
        }),
      invalidate: [['projects'], ['data-sources']],
      successMsg: (ids) => (ids.length === 1 ? 'Data source linked' : `${ids.length} data sources linked`),
      errorFallback: 'Linking data sources failed',
    }),
  );
}

/**
 * Starts a scan of every repository of the project as a background task (202 with its ticket). Its progress is followed
 * with useRepositoryScanStatus; the scan in the request (scanAllRepositories) stays for API callers.
 */
export function useStartRepositoryScan() {
  return useMutation({
    mutationFn: async (projectId: number) =>
      unwrap<BackgroundTaskTicket>(await apiResult(beaconApi().POST('/beacon/api/projects/{id}/scans', { params: { path: { id: projectId } } }))),
  });
}

export function useRepositoryScanStatus(projectId: number, ticket: BackgroundTaskTicket | null) {
  return useBackgroundTaskStatus(['projects', projectId, 'repository-scan'] as const, ticket, async (taskId) =>
    unwrap<BackgroundTaskStatus>(await apiResult(beaconApi().GET('/beacon/api/projects/{id}/scans/{taskId}', { params: { path: { id: projectId, taskId } } }))),
  );
}

// --- Knowledge sources ------------------------------------------------

/**
 * A knowledge source as the list shows it: a Confluence site or website whose pages the project imports, or a push source an external
 * system writes documents to. The stored credentials are never returned.
 */
export interface KnowledgeSourceEntry {
  id: number;
  type: KnowledgeSourceType;
  name: string;
  /** The Confluence site, or a website's start address or sitemap; null for other types. */
  baseUrl: string | null;
  /** How a website's pages are found; null for other types. */
  websiteMode: WebsiteReadMode | null;
  spaceKeys: string[];
  /** The key that names a push source in the push API; null for other types. */
  pushKey: string | null;
  /** The ids of the API keys that may write to a push source. */
  apiKeyIds: number[];
  /** Empty when the source imports pages whatever their labels. */
  labelFilter: string[];
  rootPageId: string | null;
  lastSyncedTime: string | null;
  lastFullPassTime: string | null;
  /** Set while the source is disabled: its syncs read nothing, and its pages are not given to agents or search. */
  disabledTime: string | null;
  /** Who its documents are for. */
  audience: DocumentAudience;
  createdTime: string;
  documentCount: number;
  /** The newest sync's background task and how it went; all null when the source never synced. */
  lastSyncTaskId: number | null;
  lastSyncState: BackgroundTaskState | null;
  lastSyncRequestedTime: string | null;
  lastSyncStartedTime: string | null;
  lastSyncFinishedTime: string | null;
  /** The failure code of a Failed or Skipped sync. */
  lastSyncFailureCode: string | null;
  lastSyncWarningCount: number | null;
}

/** What the add and edit forms send. On an edit, an empty e-mail and API token keep the stored credentials. */
export interface KnowledgeSourceInput {
  name: string;
  baseUrl: string;
  spaceKeys: string[];
  labelFilter: string[];
  rootPageId: string | null;
  email: string | null;
  apiToken: string | null;
}

/** What a connection test tries instead of the stored values; each left out tests the stored one. */
export interface KnowledgeSourceTestOverrides {
  baseUrl?: string | null;
  spaceKeys?: string[] | null;
  email?: string | null;
  apiToken?: string | null;
}

/** A connection test's answer: a status code only (ok, unauthorized, forbidden, not_found, …), never the site's text. */
export interface KnowledgeSourceTestResult {
  success: boolean;
  status: string;
}

const knowledgeSourcesKey = (projectId: number) => ['projects', projectId, 'knowledge-sources'] as const;

/** A question-and-answer pair of a project. */
export interface QuestionAnswerEntry {
  id: number;
  question: string;
  /** Markdown. */
  answer: string;
  /** Where the answer comes from (https), or null. */
  link: string | null;
  updatedTime: string;
}

export interface QuestionAnswerInput {
  question: string;
  answer: string;
  link: string | null;
}

/**
 * A project's question-and-answer pairs: server-paged, by question; empty while their source is disabled. The key is
 * below the sources' key: a change of a source reads the pairs again.
 */
export function useQuestionAnswers(projectId: number) {
  return usePagedList<QuestionAnswerEntry, { search: string }>({
    queryKey: [...knowledgeSourcesKey(projectId), 'question-answers'],
    path: `/beacon/api/projects/${projectId}/question-answers`,
    defaultSort: { column: 'question', direction: 'asc' },
    filters: { search: '' },
    mapFilters: (f) => ({ search: f.search === '' ? undefined : f.search }),
    urlPrefix: 'qa',
  });
}

/** Adds a pair (the first one also creates its knowledge source). The form shows a refusal itself, so no error toast. */
export function useCreateQuestionAnswer(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<QuestionAnswerInput, unknown>({
      qc,
      mutationFn: (input) => apiResult(beaconApi().POST('/beacon/api/projects/{projectId}/question-answers', { params: { path: { projectId } }, body: input })),
      invalidate: [knowledgeSourcesKey(projectId), ['projects', projectId, 'imported-documents']],
      successMsg: 'Question added',
      errorFallback: 'Adding the question failed',
      errorToast: false,
    }),
  );
}

/** Replaces a pair. The form shows a refusal itself, so no error toast. */
export function useUpdateQuestionAnswer(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<QuestionAnswerInput & { documentId: number }, unknown>({
      qc,
      mutationFn: ({ documentId, ...input }) =>
        apiResult(beaconApi().PUT('/beacon/api/projects/{projectId}/question-answers/{documentId}', { params: { path: { projectId, documentId } }, body: input })),
      invalidate: [knowledgeSourcesKey(projectId), ['projects', projectId, 'imported-documents']],
      successMsg: 'Question saved',
      errorFallback: 'Saving the question failed',
      errorToast: false,
    }),
  );
}

/** Deletes a pair. The dialog's caller shows a refusal, so no error toast here. */
export function useDeleteQuestionAnswer(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, unknown>({
      qc,
      mutationFn: (documentId) =>
        apiResult(beaconApi().DELETE('/beacon/api/projects/{projectId}/question-answers/{documentId}', { params: { path: { projectId, documentId } } })),
      invalidate: [knowledgeSourcesKey(projectId), ['projects', projectId, 'imported-documents']],
      successMsg: 'Question deleted',
      errorFallback: 'Deleting the question failed',
      errorToast: false,
    }),
  );
}

/** A reported gap or a suggested answer waiting for the project's curators. */
export interface KnowledgeSuggestionEntry {
  id: number;
  kind: KnowledgeSuggestionKind;
  question: string;
  /** Null on a gap no curator has drafted an answer for. */
  answer: string | null;
  link: string | null;
  /** How many similar questions were reported; 1 for a suggested answer. */
  reportCount: number;
  createdTime: string;
  lastReportedTime: string;
}

export type KnowledgeSuggestionFilter = '' | 'gaps' | 'pairs';

/** What waits for a review in a project, for its curators only: server-paged, the most reported first. */
export function useKnowledgeSuggestions(projectId: number) {
  return usePagedList<KnowledgeSuggestionEntry, { kind: string }>({
    queryKey: [...knowledgeSourcesKey(projectId), 'suggestions'],
    path: `/beacon/api/projects/${projectId}/knowledge-suggestions`,
    filters: { kind: '' },
    mapFilters: (f) => ({
      kind:
        f.kind === 'gaps' ? KnowledgeSuggestionKind.Gap : f.kind === 'pairs' ? KnowledgeSuggestionKind.Pair : undefined,
    }),
    urlPrefix: 'review',
  });
}

/** Makes a pair of the reviewed text and removes the suggestion. The form shows a refusal itself, so no error toast. */
export function useAcceptKnowledgeSuggestion(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<QuestionAnswerInput & { suggestionId: number }, unknown>({
      qc,
      mutationFn: ({ suggestionId, ...input }) =>
        apiResult(
          beaconApi().POST('/beacon/api/projects/{projectId}/knowledge-suggestions/{suggestionId}/accept', {
            params: { path: { projectId, suggestionId } },
            body: input,
          }),
        ),
      invalidate: [knowledgeSourcesKey(projectId), ['projects', projectId, 'imported-documents']],
      successMsg: 'Question added',
      errorFallback: 'Accepting the suggestion failed',
      errorToast: false,
    }),
  );
}

/** Saves an edited suggestion, which keeps waiting. The form shows a refusal itself, so no error toast. */
export function useUpdateKnowledgeSuggestion(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<QuestionAnswerInput & { suggestionId: number }, unknown>({
      qc,
      mutationFn: ({ suggestionId, ...input }) =>
        apiResult(
          beaconApi().PUT('/beacon/api/projects/{projectId}/knowledge-suggestions/{suggestionId}', {
            params: { path: { projectId, suggestionId } },
            body: input,
          }),
        ),
      invalidate: [[...knowledgeSourcesKey(projectId), 'suggestions']],
      successMsg: 'Suggestion saved',
      errorFallback: 'Saving the suggestion failed',
      errorToast: false,
    }),
  );
}

/** Deletes a suggestion. The dialog's caller shows a refusal, so no error toast here. */
export function useDismissKnowledgeSuggestion(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, unknown>({
      qc,
      mutationFn: (suggestionId) =>
        apiResult(
          beaconApi().DELETE('/beacon/api/projects/{projectId}/knowledge-suggestions/{suggestionId}', {
            params: { path: { projectId, suggestionId } },
          }),
        ),
      invalidate: [[...knowledgeSourcesKey(projectId), 'suggestions']],
      successMsg: 'Suggestion dismissed',
      errorFallback: 'Dismissing the suggestion failed',
      errorToast: false,
    }),
  );
}

/** A project's knowledge sources: server-paged (20 rows), by name. */
export function useKnowledgeSources(projectId: number) {
  return usePagedList<KnowledgeSourceEntry>({
    queryKey: knowledgeSourcesKey(projectId),
    path: `/beacon/api/projects/${projectId}/knowledge-sources`,
    urlPrefix: 'knowledge',
  });
}

/** Adds a knowledge source. The form shows a refusal itself, so no error toast. */
export function useCreateKnowledgeSource(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<KnowledgeSourceInput, unknown>({
      qc,
      mutationFn: (input) => apiResult(beaconApi().POST('/beacon/api/projects/{projectId}/knowledge-sources', { params: { path: { projectId } }, body: input })),
      invalidate: [knowledgeSourcesKey(projectId)],
      successMsg: 'Knowledge source added. Test its connection, then sync it.',
      errorFallback: 'Adding the knowledge source failed',
      errorToast: false,
    }),
  );
}

/** Changes a knowledge source. The form shows a refusal itself, so no error toast. */
export function useUpdateKnowledgeSource(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ id: number; input: KnowledgeSourceInput }, unknown>({
      qc,
      mutationFn: ({ id, input }) => apiResult(beaconApi().PUT('/beacon/api/knowledge-sources/{id}', { params: { path: { id } }, body: input })),
      invalidate: [knowledgeSourcesKey(projectId)],
      successMsg: 'Knowledge source saved',
      errorFallback: 'Saving the knowledge source failed',
      errorToast: false,
    }),
  );
}

/** What the website form sends. */
export interface WebsiteSourceInput {
  name: string;
  baseUrl: string;
  mode: WebsiteReadMode;
}

/** Adds a website. The form shows a refusal itself, so no error toast. */
export function useCreateWebsiteSource(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<WebsiteSourceInput, unknown>({
      qc,
      mutationFn: (input) => apiResult(beaconApi().POST('/beacon/api/projects/{projectId}/website-sources', { params: { path: { projectId } }, body: input })),
      invalidate: [knowledgeSourcesKey(projectId)],
      successMsg: 'Website added. Test its connection, then sync it.',
      errorFallback: 'Adding the website failed',
      errorToast: false,
    }),
  );
}

/** Changes a website. The form shows a refusal itself, so no error toast. */
export function useUpdateWebsiteSource(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ id: number; input: WebsiteSourceInput }, unknown>({
      qc,
      mutationFn: ({ id, input }) => apiResult(beaconApi().PUT('/beacon/api/website-sources/{id}', { params: { path: { id } }, body: input })),
      invalidate: [knowledgeSourcesKey(projectId)],
      successMsg: 'Website saved',
      errorFallback: 'Saving the website failed',
      errorToast: false,
    }),
  );
}

/** Asks the site for its robots.txt and address: the stored address, or the one given. The caller shows the answer. */
export function useTestWebsiteSource() {
  return useMutation({
    mutationFn: async ({ id, overrides }: { id: number; overrides?: Partial<Pick<WebsiteSourceInput, 'baseUrl' | 'mode'>> }) =>
      unwrap<KnowledgeSourceTestResult>(
        await apiResult(beaconApi().POST('/beacon/api/website-sources/{id}/test', { params: { path: { id } }, body: overrides ?? {} })),
      ),
  });
}

/** Adds a push source. The form shows a refusal itself, so no error toast. */
export function useCreatePushSource(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ name: string; key: string; apiKeyIds: number[] }, unknown>({
      qc,
      mutationFn: (input) => apiResult(beaconApi().POST('/beacon/api/projects/{projectId}/push-sources', { params: { path: { projectId } }, body: input })),
      invalidate: [knowledgeSourcesKey(projectId)],
      successMsg: 'Push source added',
      errorFallback: 'Adding the push source failed',
      errorToast: false,
    }),
  );
}

/** Adds an upload source. The form shows a refusal itself, so no error toast. */
export function useCreateUploadSource(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ name: string }, unknown>({
      qc,
      mutationFn: (input) => apiResult(beaconApi().POST('/beacon/api/projects/{projectId}/upload-sources', { params: { path: { projectId } }, body: input })),
      invalidate: [knowledgeSourcesKey(projectId)],
      successMsg: 'Upload source added. Open its files to upload one.',
      errorFallback: 'Adding the upload source failed',
      errorToast: false,
    }),
  );
}

/** A document of an upload source: its file name, the title read from it, and the size of its text. */
export interface UploadedDocumentEntry {
  id: number;
  fileName: string;
  title: string;
  contentBytes: number | null;
  uploadedTime: string;
}

/** An upload source's documents: server-paged, by file name; empty while the source is disabled. */
export function useUploadedDocuments(projectId: number, knowledgeSourceId: number) {
  return usePagedList<UploadedDocumentEntry>({
    queryKey: [...knowledgeSourcesKey(projectId), knowledgeSourceId, 'uploaded-documents'],
    path: `/beacon/api/upload-sources/${knowledgeSourceId}/documents`,
    defaultSort: { column: 'fileName', direction: 'asc' },
    urlPrefix: 'files',
  });
}

/**
 * Uploads one file; it is read as a background task (202 with its ticket). Sent as a form without the typed client, which
 * sends a body as text and would damage a binary file.
 */
export function useUploadDocument(knowledgeSourceId: number) {
  return useMutation({
    mutationFn: async ({ file, replace, expectedAudience }: { file: File; replace: boolean; expectedAudience: DocumentAudience }) => {
      const form = new FormData();
      form.append('file', file, file.name);
      form.append('replace', String(replace));
      form.append('expectedAudience', String(expectedAudience));
      const response = await beaconFetch(`/beacon/api/upload-sources/${knowledgeSourceId}/uploads`, { method: 'POST', body: form });
      const body = await response.text();
      if (!response.ok) {
        throw new ApiError(response.status, body);
      }
      return JSON.parse(body) as BackgroundTaskTicket;
    },
  });
}

export function useDocumentUploadStatus(knowledgeSourceId: number, ticket: BackgroundTaskTicket | null) {
  return useBackgroundTaskStatus(
    ['upload-sources', knowledgeSourceId, 'upload'] as const,
    ticket,
    async (taskId) => unwrap<BackgroundTaskStatus>(await apiResult(beaconApi().GET('/beacon/api/upload-sources/{id}/uploads/{taskId}', { params: { path: { id: knowledgeSourceId, taskId } } }))),
    { retryReads: 3, retryDelayMs: 1000 },
  );
}

/** Deletes an uploaded document. The dialog shows a refusal, so no error toast here. */
export function useDeleteUploadedDocument(projectId: number, knowledgeSourceId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, unknown>({
      qc,
      mutationFn: (documentId) =>
        apiResult(beaconApi().DELETE('/beacon/api/upload-sources/{id}/documents/{documentId}', { params: { path: { id: knowledgeSourceId, documentId } } })),
      invalidate: [knowledgeSourcesKey(projectId), ['projects', projectId, 'imported-documents']],
      successMsg: 'Document deleted',
      errorFallback: 'Deleting the document failed',
      errorToast: false,
    }),
  );
}

/** Changes a push source's name and the whole list of API keys that may write to it. The form shows a refusal itself. */
export function useUpdatePushSource(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ id: number; name: string; apiKeyIds: number[] }, unknown>({
      qc,
      mutationFn: ({ id, name, apiKeyIds }) => apiResult(beaconApi().PUT('/beacon/api/push-sources/{id}', { params: { path: { id } }, body: { name, apiKeyIds } })),
      invalidate: [knowledgeSourcesKey(projectId)],
      successMsg: 'Push source saved',
      errorFallback: 'Saving the push source failed',
      errorToast: false,
    }),
  );
}

/**
 * Removes a knowledge source: archives it, wipes its credentials and removes its pages from Beacon. The caller shows a
 * refusal itself (a 409 while a sync is queued or running), so no error toast.
 */
export function useRemoveKnowledgeSource(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, void>({
      qc,
      mutationFn: (id) => apiResult(beaconApi().DELETE('/beacon/api/knowledge-sources/{id}', { params: { path: { id } } })),
      invalidate: [knowledgeSourcesKey(projectId), ['projects', projectId, 'imported-documents']],
      successMsg: 'Knowledge source removed',
      errorFallback: 'Removing the knowledge source failed',
      errorToast: false,
    }),
  );
}

/** Disables a knowledge source (its syncs read nothing, and its pages are not given to agents or search) or enables it again. */
export function useSetKnowledgeSourceEnabled(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ id: number; enabled: boolean }, unknown>({
      qc,
      mutationFn: ({ id, enabled }) => apiResult(beaconApi().PUT('/beacon/api/knowledge-sources/{id}/enabled', { params: { path: { id } }, body: { enabled } })),
      invalidate: [knowledgeSourcesKey(projectId)],
      successMsg: ({ enabled }) => (enabled ? 'Knowledge source enabled' : 'Knowledge source disabled'),
      errorFallback: 'Changing the knowledge source failed',
    }),
  );
}

/** Changes whom a knowledge source's documents are for; 409 when they are no longer for `expectedAudience`. The dialog shows a refusal itself, so no error toast. */
export function useSetKnowledgeSourceAudience(projectId: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ id: number; audience: DocumentAudience; expectedAudience: DocumentAudience }, unknown>({
      qc,
      mutationFn: ({ id, audience, expectedAudience }) =>
        apiResult(beaconApi().PUT('/beacon/api/knowledge-sources/{id}/audience', { params: { path: { id } }, body: { audience, expectedAudience } })),
      invalidate: [knowledgeSourcesKey(projectId), ['projects', projectId, 'imported-documents']],
      successMsg: 'Audience changed',
      errorFallback: 'Changing the audience failed',
      errorToast: false,
    }),
  );
}

/** One call to the site with the stored settings, or with the overrides given; saves nothing. */
export function useTestKnowledgeSource() {
  return useMutation({
    mutationFn: async ({ id, overrides }: { id: number; overrides?: KnowledgeSourceTestOverrides }) =>
      unwrap<KnowledgeSourceTestResult>(await apiResult(beaconApi().POST('/beacon/api/knowledge-sources/{id}/test', { params: { path: { id } }, body: overrides ?? {} }))),
  });
}

/** Starts a sync as a background task (202 with its ticket); 429 while one is queued or running. */
export function useStartKnowledgeSourceSync() {
  return useMutation({
    mutationFn: async (id: number) => unwrap<BackgroundTaskTicket>(await apiResult(beaconApi().POST('/beacon/api/knowledge-sources/{id}/syncs', { params: { path: { id } } }))),
  });
}

export function useKnowledgeSourceSyncStatus(knowledgeSourceId: number, ticket: BackgroundTaskTicket | null) {
  return useBackgroundTaskStatus(
    ['knowledge-sources', knowledgeSourceId, 'sync'] as const,
    ticket,
    async (taskId) => unwrap<BackgroundTaskStatus>(await apiResult(beaconApi().GET('/beacon/api/knowledge-sources/{id}/syncs/{taskId}', { params: { path: { id: knowledgeSourceId, taskId } } }))),
    { retryReads: 3, retryDelayMs: 1000 },
  );
}
