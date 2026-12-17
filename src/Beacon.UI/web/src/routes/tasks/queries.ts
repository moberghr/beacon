import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap } from '@/lib/api';
import { beaconApi, apiResult } from '@/api/client';
import type { TaskPriority } from '@/lib/enums';
import { createSimpleMutation } from '@/lib/mutations';
import { usePagedList } from '@/lib/usePagedList';

export interface TaskEntry {
  id: number;
  subscriptionName: string;
  queryName: string;
  latestResultCount: number;
  notificationCount: number;
  executionCount: number;
  uniqueResultCounts: number;
  createdAt: string;
  resolved: boolean;
  resolvedAt: string | null;
  resolvedByUserName: string | null;
  aiActorId: number | null;
  aiActorName: string | null;
}


/**
 * The caller may snooze, reprioritise and release the task: it is the task's assignee, or an Admin. The server enforces
 * the same rule; this only decides which actions the page offers.
 */
export function canWorkTask(task: Pick<TaskDetail, 'assignedToCaller'>, isAdmin: boolean | undefined): boolean {
  return task.assignedToCaller || isAdmin === true;
}

/**
 * The caller may resolve the task: it is the task's assignee (anyone else claims it first), or an Admin while nobody is
 * assigned. A task assigned to someone else is resolved by that person, or reassigned first. The server enforces it.
 */
export function canResolveTask(
  task: Pick<TaskDetail, 'assignedToCaller' | 'hasAssignee'>,
  isAdmin: boolean | undefined,
): boolean {
  return task.assignedToCaller || (isAdmin === true && !task.hasAssignee);
}

/** The caller may assign the task to itself: it is unassigned (anyone may claim it), or the caller is an Admin. */
export function canClaimTask(
  task: Pick<TaskDetail, 'assignedToCaller' | 'hasAssignee'>,
  isAdmin: boolean | undefined,
): boolean {
  return !task.assignedToCaller && (!task.hasAssignee || isAdmin === true);
}

export interface TaskDetail {
  id: number;
  queryId: number;
  queryName: string;
  subscriptionId: number;
  subscriptionName: string;
  subscriptionDescription: string | null;
  latestResultCount: number;
  notificationCount: number;
  lastNotificationAt: string | null;
  createdAt: string;
  resolved: boolean;
  resolvedAt: string | null;
  resolvedByUserName: string | null;
  resolutionNotes: string | null;
  aiActorId: number | null;
  aiActorName: string | null;
  lastExecutionAt: string | null;
  cronExpression: string | null;
  priority: TaskPriority;
  /** The task is assigned to someone (the assignee's id is never sent). */
  hasAssignee: boolean;
  /** The assignee's display name or a neutral "User {id}" label; null when the assignee is not a Beacon user. */
  assigneeUserName: string | null;
  /** The signed-in caller is the task's assignee (decided by the server, which also matches older assignments). */
  assignedToCaller: boolean;
  snoozedUntil: string | null;
  slaHours: number | null;
  watcherCount: number;
  isWatching: boolean;
  /** The task's subscription is managed by an AI actor whose creator is recorded. */
  hasOwner: boolean;
  /** That creator's display name or a neutral "User {id}" label; never an id. */
  ownerDisplayName: string | null;
}

export interface TaskExecutionItem {
  id: number;
  executedAt: string;
  durationMs: number;
  rowCount: number;
  status: string;
}
export interface TaskExecutionsResult {
  taskId: number;
  executions: TaskExecutionItem[];
}

export interface TaskRelatedItem {
  id: number;
  createdAt: string;
  latestResultCount: number;
  resolved: boolean;
  resolvedAt: string | null;
}
export interface TaskRelatedResult {
  taskId: number;
  related: TaskRelatedItem[];
}

export interface TaskResultHistoryItem {
  sampledAt: string;
  resultCount: number;
}
export interface TaskResultHistoryResult {
  taskId: number;
  points: TaskResultHistoryItem[];
}

export interface TaskCommentItem {
  id: number;
  content: string;
  userName: string | null;
  createdAt: string;
}
export interface TaskCommentsResult {
  taskId: number;
  comments: TaskCommentItem[];
}

export type TaskStatusFilter = 'all' | 'unresolved' | 'resolved';

/** The tasks grid: server-paged, newest first, filtered by status tab; state lives in the URL. */
export function useTasksList() {
  return usePagedList<TaskEntry, { status: TaskStatusFilter }>({
    queryKey: ['tasks'],
    path: '/beacon/api/tasks',
    filters: { status: 'unresolved' },
    mapFilters: x => ({ resolved: x.status === 'all' ? undefined : x.status === 'resolved' }),
    defaultSort: { column: 'createdAt', direction: 'desc' },
  });
}

export function useTaskDetailQuery(id: number | undefined) {
  return useQuery({
    queryKey: ['task', id],
    queryFn: async () => unwrap<TaskDetail>(await apiResult(beaconApi().GET('/beacon/api/tasks/{id}', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

export function useTaskExecutionsQuery(id: number | undefined) {
  return useQuery({
    queryKey: ['tasks', 'executions', id],
    queryFn: async () =>
      unwrap<TaskExecutionsResult>(await apiResult(beaconApi().GET('/beacon/api/tasks/{id}/executions', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

export function useTaskRelatedQuery(id: number | undefined) {
  return useQuery({
    queryKey: ['tasks', 'related', id],
    queryFn: async () =>
      unwrap<TaskRelatedResult>(await apiResult(beaconApi().GET('/beacon/api/tasks/{id}/related', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

export function useTaskResultHistoryQuery(id: number | undefined) {
  return useQuery({
    queryKey: ['tasks', 'result-history', id],
    queryFn: async () =>
      unwrap<TaskResultHistoryResult>(await apiResult(beaconApi().GET('/beacon/api/tasks/{id}/result-history', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

export function useTaskCommentsQuery(id: number | undefined) {
  return useQuery({
    queryKey: ['tasks', 'comments', id],
    queryFn: async () =>
      unwrap<TaskCommentsResult>(await apiResult(beaconApi().GET('/beacon/api/tasks/{id}/comments', { params: { path: { id: id as number } } }))),
    enabled: typeof id === 'number' && Number.isFinite(id),
  });
}

export function useAddTaskComment(id: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<string, { id: number }>({
      qc,
      mutationFn: async (content) => {
        const r = await apiResult(beaconApi().POST('/beacon/api/tasks/{id}/comments', { params: { path: { id } }, body: { content } }));
        return { id: r.id ?? 0 };
      },
      invalidate: [['tasks', 'comments', id]],
      errorFallback: 'Add comment failed',
    }),
  );
}

export function useResolveTask() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ id: number; resolutionNotes: string | null }, void>({
      qc,
      mutationFn: ({ id, resolutionNotes }) =>
        apiResult(beaconApi().POST('/beacon/api/tasks/{id}/resolve', { params: { path: { id } }, body: { resolutionNotes } })),
      invalidate: (vars) => [['tasks'], ['task', vars.id]],
      errorFallback: 'Resolve task failed',
    }),
  );
}

// ---------- New mutations (assign / snooze / priority / watch / sla) ---------

const taskInvalidations = (id: number) => [['task', id], ['tasks']] as const;

export function useAssignTask(id: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ assigneeUserId: string | null }, void>({
      qc,
      mutationFn: (vars) => apiResult(beaconApi().POST('/beacon/api/tasks/{id}/assign', { params: { path: { id } }, body: vars })),
      invalidate: [...taskInvalidations(id)],
      successMsg: 'Assignment updated',
      errorFallback: 'Assign failed',
    }),
  );
}

export function useSnoozeTask(id: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ snoozeUntil: string | null }, void>({
      qc,
      mutationFn: (vars) => apiResult(beaconApi().POST('/beacon/api/tasks/{id}/snooze', { params: { path: { id } }, body: vars as never })),
      invalidate: [...taskInvalidations(id)],
      successMsg: 'Snooze updated',
      errorFallback: 'Snooze failed',
    }),
  );
}

export function useSetTaskPriority(id: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ priority: TaskPriority }, void>({
      qc,
      mutationFn: (vars) => apiResult(beaconApi().POST('/beacon/api/tasks/{id}/priority', { params: { path: { id } }, body: vars })),
      invalidate: [...taskInvalidations(id)],
      successMsg: 'Priority updated',
      errorFallback: 'Priority change failed',
    }),
  );
}

export function useWatchTask(id: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<void, void>({
      qc,
      mutationFn: () => apiResult(beaconApi().POST('/beacon/api/tasks/{id}/watch', { params: { path: { id } } })),
      invalidate: [...taskInvalidations(id)],
      successMsg: 'Watching task',
      errorFallback: 'Failed to watch task',
    }),
  );
}

export function useUnwatchTask(id: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<void, void>({
      qc,
      mutationFn: () => apiResult(beaconApi().POST('/beacon/api/tasks/{id}/unwatch', { params: { path: { id } } })),
      invalidate: [...taskInvalidations(id)],
      successMsg: 'Stopped watching',
      errorFallback: 'Failed to unwatch task',
    }),
  );
}

export function useSetSubscriptionSla(subscriptionId: number, taskId?: number) {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ slaHours: number | null }, void>({
      qc,
      mutationFn: (vars) => apiResult(beaconApi().POST('/beacon/api/subscriptions/{id}/sla', { params: { path: { id: subscriptionId } }, body: vars })),
      invalidate:
        typeof taskId === 'number'
          ? [['task', taskId], ['tasks']]
          : [['tasks']],
      successMsg: 'SLA updated',
      errorFallback: 'SLA update failed',
    }),
  );
}
