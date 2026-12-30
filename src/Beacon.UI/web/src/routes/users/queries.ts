import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap } from '@/lib/api';
import { beaconApi, apiResult } from '@/api/client';
import { usePagedList } from '@/lib/usePagedList';
import { createSimpleMutation } from '@/lib/mutations';
import { OwnedResourceKind } from '@/lib/enums';
import type { PagedList } from '@/lib/paging';
import { useAccess } from '@/auth/useAuth';
import { ChangeApprovalKind } from '@/lib/enums';
import { toast } from 'sonner';
import { useNavigate } from 'react-router-dom';

export interface UserRoleEntry {
  id: number;
  name: string;
  level: number;
  /** True when an identity provider access mapping gave the role. */
  fromIdentityProvider?: boolean;
  /** True when the host application gave the role (its user resolver). */
  fromHost?: boolean;
  /** False while its source (a mapping, the host) still gives the role: removing it here would be undone on the user's next call. */
  canRemove?: boolean;
  /** True for such a role when the caller is an Admin: it may be removed anyway, and may come back on the next call. */
  canForceRemove?: boolean;
}

export interface UserEntry {
  id: number;
  userName: string;
  email: string | null;
  displayName: string | null;
  isInternalUser: boolean;
  isSuperAdmin: boolean;
  isEnabled: boolean;
  lastLoginAt: string | null;
  roles: UserRoleEntry[];
}

export interface RoleEntry {
  id: number;
  name: string;
  description: string | null;
  level: number;
  isSystemRole: boolean;
  /** The functional permission a functional role grants (e.g. `Auditor`); null for Admin, Editor, Viewer and others. */
  permission?: string | null;
}

interface GetRolesResult {
  entries: RoleEntry[];
}

export interface CreateInternalUserPayload {
  userName: string;
  email: string | null;
  displayName: string | null;
  password: string;
  roleIds: number[];
}

export interface CreateExternalUserPayload {
  externalId: string;
  userName: string;
  email: string | null;
  displayName: string | null;
  roleIds: number[];
}

export interface UpdateUserPayload {
  userName: string;
  email: string | null;
  displayName: string | null;
  isEnabled: boolean;
}

/** A resource a user owns, created or changed last (times as ISO strings). */
export interface OwnedResource {
  id: number;
  kind: OwnedResourceKind;
  name: string;
  /** Its owner: scheduled runs act with the owner's access. Recipients and migration jobs have no owner. */
  isOwner: boolean;
  isCreator: boolean;
  isLastModifier: boolean;
  /** True for a resource in a project the caller cannot read: listed by id and kind, its name empty. */
  nameWithheld: boolean;
  createdTime: string;
  modifiedTime: string | null;
}

export const OWNED_RESOURCES_PAGE_SIZE = 10;

const USERS_ALL_KEY = ['users'] as const;
const ROLES_KEY = ['users', 'roles'] as const;

/** The users grid: server-paged, alphabetical by user name, search in the URL. */
export function useUsersList() {
  return usePagedList<UserEntry, { search: string }>({
    queryKey: USERS_ALL_KEY,
    path: '/beacon/api/users',
    filters: { search: '' },
    defaultSort: { column: 'userName', direction: 'asc' },
  });
}

export function useRolesQuery() {
  return useQuery({
    queryKey: ROLES_KEY,
    queryFn: async () => unwrap<GetRolesResult>(await apiResult(beaconApi().GET('/beacon/api/users/roles'))),
  });
}

export function useCreateInternalUser() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<CreateInternalUserPayload, void>({
      qc,
      mutationFn: (payload) => apiResult(beaconApi().POST('/beacon/api/users/internal', { body: payload as never })),
      invalidate: [USERS_ALL_KEY],
      errorFallback: 'Create user failed',
    }),
  );
}

export function useCreateExternalUser() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<CreateExternalUserPayload, void>({
      qc,
      mutationFn: (payload) => apiResult(beaconApi().POST('/beacon/api/users/external', { body: payload as never })),
      invalidate: [USERS_ALL_KEY],
      errorFallback: 'Create user failed',
    }),
  );
}

export function useUpdateUser() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ id: number; payload: UpdateUserPayload }, void>({
      qc,
      mutationFn: ({ id, payload }) => apiResult(beaconApi().PUT('/beacon/api/users/{id}', { params: { path: { id } }, body: payload as never })),
      invalidate: [USERS_ALL_KEY],
      errorFallback: 'Update user failed',
    }),
  );
}

/**
 * Replaces the user's roles (`PUT /users/{id}/roles`, the complete set). Not toasted: the dialog shows the server's
 * reason (400 separation of duties or an unknown role, 403 a change the caller may not make) beside the roles.
 */
export function useSetUserRoles() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<{ id: number; roleIds: number[]; force?: boolean }, void>({
      qc,
      // force: removes a role an identity provider access mapping still gives (an Admin's alone).
      mutationFn: ({ id, roleIds, force }) =>
        apiResult(
          beaconApi().PUT('/beacon/api/users/{id}/roles', {
            params: { path: { id } },
            body: force ? { roleIds, force } : { roleIds },
          }),
        ),
      invalidate: [USERS_ALL_KEY],
      errorFallback: 'Saving the roles failed',
      errorToast: false,
    }),
  );
}

export function useToggleUserEnabled() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, void>({
      qc,
      mutationFn: (id) => apiResult(beaconApi().POST('/beacon/api/users/{id}/toggle-enabled', { params: { path: { id } } })),
      invalidate: [USERS_ALL_KEY],
      errorFallback: 'Toggle user enabled failed',
    }),
  );
}

/**
 * Signs out every session of the user (`POST /users/{id}/sign-out-everywhere`): their security stamp changes, so each
 * session ends at its next check against the user store. Their API keys keep working.
 */
export function useSignUserOutEverywhere() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<number, void>({
      qc,
      mutationFn: (id) => apiResult(beaconApi().POST('/beacon/api/users/{id}/sign-out-everywhere', { params: { path: { id } } })),
      invalidate: [USERS_ALL_KEY],
      errorFallback: 'Signing the user out failed',
    }),
  );
}

/**
 * One page of the live resources of `kind` the user owns, created or changed last (oldest first), for an Auditor or a
 * UserAdmin; read only while `enabled`.
 */
export function useOwnedResources(userId: number, kind: OwnedResourceKind, page: number, enabled: boolean) {
  return useQuery({
    queryKey: [...USERS_ALL_KEY, userId, 'owned-resources', kind, page],
    queryFn: async () =>
      unwrap<PagedList<OwnedResource>>(
        await apiResult(beaconApi().GET('/beacon/api/users/{id}/owned-resources', { params: { path: { id: userId }, query: { Kind: kind, Page: page, PageSize: OWNED_RESOURCES_PAGE_SIZE } } })),
      ),
    enabled,
    placeholderData: keepPreviousData,
  });
}

// Under 'approvals', so a decision on a request refreshes it with the rest of the approvals.
const PENDING_ADMIN_GRANTS_KEY = ['approvals', 'changes', 'pending-admin-grants'] as const;

interface PendingAdminGrant {
  id: number;
  resourceId: number;
}

/** Request id by user id: the Admin role grants waiting for approval. Only an Admin reads them. */
async function fetchPendingAdminGrants(): Promise<Map<number, number>> {
  const page = unwrap<PagedList<PendingAdminGrant>>(
    await apiResult(beaconApi().GET('/beacon/api/approvals/changes', { params: { query: { Kind: ChangeApprovalKind.AdminRoleGrant, Page: 0, PageSize: 100 } } })),
  );
  return new Map(page.items.map(x => [x.resourceId, x.id]));
}

/** The users whose grant of the Admin role waits for approval, for a live Admin; empty for anyone else. */
export function usePendingAdminGrants() {
  const { isAdmin } = useAccess();
  const query = useQuery({
    queryKey: PENDING_ADMIN_GRANTS_KEY,
    queryFn: fetchPendingAdminGrants,
    enabled: isAdmin,
  });
  return query.data ?? new Map<number, number>();
}

/**
 * Around a save that grants the Admin role: `watch` reads the pending grants before it, and the function it returns
 * reads them again after it and, when the grant was submitted rather than applied, says so with a link to the request.
 * The role save and the create answer nothing about it, so the approvals list is the one place to ask. `userId` is the
 * user being edited; null for a user being created (a request that was not there before is the new user's).
 */
export function useAdminGrantWatch() {
  const qc = useQueryClient();
  const navigate = useNavigate();
  const { isAdmin } = useAccess();

  return async (userId: number | null) => {
    if (!isAdmin) {
      return async () => {};
    }

    const before = await qc.fetchQuery({ queryKey: PENDING_ADMIN_GRANTS_KEY, queryFn: fetchPendingAdminGrants, staleTime: 0 }).catch(() => null);

    return async () => {
      const after = await qc.fetchQuery({ queryKey: PENDING_ADMIN_GRANTS_KEY, queryFn: fetchPendingAdminGrants, staleTime: 0 }).catch(() => null);
      const submitted = [...(after?.entries() ?? [])].find(([user, request]) =>
        userId != null ? user === userId : !new Set(before?.values()).has(request),
      );
      if (!submitted) {
        return;
      }

      toast.info('Admin role submitted for approval: the user does not hold it until another Admin approves.', {
        action: { label: 'View request', onClick: () => void navigate(`/approvals/changes/${submitted[1]}`) },
      });
    };
  };
}
