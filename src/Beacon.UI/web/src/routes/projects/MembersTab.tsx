import { useEffect, useState } from 'react';
import { AlertTriangle, UserPlus, Users, X } from 'lucide-react';
import { Banner, Button, CardBody, Input, Pill, Seg, type SegOption } from '@/components/beacon';
import { DataTable, type Column } from '@/components/data/DataTable';
import { EmptyState } from '@/components/data/EmptyState';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { ProjectMemberSource, ProjectRole } from '@/lib/enums';
import { formatRelativeTime } from '@/lib/format';
import {
  MEMBER_SEARCH_MIN_LENGTH,
  PROJECT_ROLE_LABEL,
  useMemberCandidates,
  useProjectMembers,
  useRemoveProjectMember,
  useSetProjectMember,
  userLabel,
  type ProjectMemberEntry,
} from './queries';

const ROLES = [ProjectRole.Viewer, ProjectRole.Editor, ProjectRole.ProjectAdmin];

// Seg works on strings; the role travels as its enum value.
const ROLE_OPTIONS: SegOption<string>[] = ROLES.map(x => ({ value: String(x), label: PROJECT_ROLE_LABEL[x] }));

const toRole = (value: string) => Number(value) as ProjectRole;

/** Why a membership the server marks as not the caller's to change is shown read-only. */
export const ADMIN_ONLY_MEMBERSHIP_NOTE = 'Only an Admin can change this membership.';

/** Why a membership an identity provider access mapping wrote is shown read-only. */
export const IDP_MANAGED_MEMBERSHIP_NOTE = 'Managed by the identity provider: change the role or group there.';

/** What removing a membership a mapping still gives anyway (an Admin's alone) does not undo. */
export const FORCE_REMOVAL_NOTE =
  'An identity provider access mapping gave this membership. If the mapping still applies, the identity provider may add it back at the user\'s next call.';

const fromIdentityProvider = (member: ProjectMemberEntry) => member.source === ProjectMemberSource.IdentityProvider;

interface Removal {
  member: ProjectMemberEntry;
  /** Removes a membership a mapping still gives, anyway. */
  force: boolean;
}

/**
 * A project's members: who has which role, adding users found by display name, changing roles and removing members. Shown
 * only to a caller who manages the project's members while Beacon (not the host) manages membership.
 */
export function MembersTab({ projectId }: { projectId: number }) {
  const members = useProjectMembers(projectId);
  const setMember = useSetProjectMember(projectId);
  const removeMember = useRemoveProjectMember(projectId);
  const [removing, setRemoving] = useState<Removal | null>(null);

  const rows = members.items;
  const allOnOnePage = (members.data?.totalCount ?? 0) <= rows.length;
  const hasActiveProjectAdmin = rows.some(x => x.isActive && x.role === ProjectRole.ProjectAdmin);
  // The labelled "Remove anyway" action needs a wider last column than the remove icon.
  const offersForcedRemoval = rows.some(x => x.canForceRemove);

  const columns: Column<ProjectMemberEntry>[] = [
    {
      key: 'displayName',
      sortKey: 'displayName',
      header: 'Member',
      render: r => (
        <span className="flex items-center gap-2">
          <span className="font-semibold text-text">{userLabel(r.userId, r.displayName)}</span>
          {fromIdentityProvider(r) && <Pill title="Added by an identity provider access mapping">Entra</Pill>}
          {!r.isActive && <Pill title="Disabled or archived: this membership grants nothing">Inactive</Pill>}
        </span>
      ),
    },
    {
      key: 'role',
      sortKey: 'role',
      header: 'Role',
      render: r => r.canChange
        ? (
          <Seg
            ariaLabel={`Role of ${userLabel(r.userId, r.displayName)}`}
            options={ROLE_OPTIONS}
            value={String(r.role)}
            onChange={value => {
              if (toRole(value) !== r.role) {
                setMember.mutate({ userId: r.userId, role: toRole(value) });
              }
            }}
          />
        )
        : (
          <span className="flex items-center gap-2">
            <Pill>{PROJECT_ROLE_LABEL[r.role]}</Pill>
            <span className="text-xs text-text-muted">
              {fromIdentityProvider(r) ? IDP_MANAGED_MEMBERSHIP_NOTE : ADMIN_ONLY_MEMBERSHIP_NOTE}
            </span>
          </span>
        ),
    },
    {
      key: 'addedAt',
      sortKey: 'addedAt',
      header: 'Added',
      render: r => <span className="text-text-muted">{formatRelativeTime(r.addedAt)}</span>,
    },
    {
      key: 'actions',
      header: '',
      render: r => (r.canRemove ?? r.canChange)
        ? (
          <Button
            variant="ghost"
            size="sm"
            aria-label={`Remove ${userLabel(r.userId, r.displayName)}`}
            title="Remove member"
            onClick={() => setRemoving({ member: r, force: false })}
            icon={<X />}
          />
        )
        : r.canForceRemove && (
          <Button
            variant="ghost"
            size="sm"
            aria-label={`Remove ${userLabel(r.userId, r.displayName)} anyway`}
            title="Remove this membership although an identity provider access mapping still gives it"
            onClick={() => setRemoving({ member: r, force: true })}
          >
            Remove anyway
          </Button>
        ),
    },
  ];

  const onConfirmRemove = async () => {
    if (removing == null) return;
    try {
      await removeMember.mutateAsync({ userId: removing.member.userId, force: removing.force });
      setRemoving(null);
    } catch {
      // Error toast already raised by the remove mutation hook.
    }
  };

  const removingLabel = removing ? userLabel(removing.member.userId, removing.member.displayName) : '';

  return (
    <>
      <CardBody className="flex flex-col gap-4">
        <AddMember projectId={projectId} />

        {members.isError && (
          <EmptyState
            icon={<AlertTriangle />}
            title="Failed to load members"
            description={members.error instanceof Error ? members.error.message : 'Unknown error'}
          />
        )}

        {!members.isLoading && !members.isError && allOnOnePage && !hasActiveProjectAdmin && (
          <Banner
            tone="warn"
            icon={<AlertTriangle />}
            title="This project has no active project admin"
            sub="Only Admins can manage its members and link data sources until someone is made project admin."
          />
        )}
      </CardBody>

      {!members.isError && (
        <CardBody flush>
          <DataTable
            columns={columns}
            rows={rows}
            {...members.tableProps}
            rowKey={r => r.userId}
            gridTemplate={offersForcedRemoval ? '1.6fr 2fr 0.9fr 130px' : '1.6fr 2fr 0.9fr 60px'}
            ariaLabel="Project members"
            empty={
              <EmptyState
                icon={<Users />}
                title={members.isLoading ? 'Loading members…' : 'No members yet'}
                description={members.isLoading ? '' : 'Add people by display name above. Once the project is restricted, only its members and Admins can use it.'}
              />
            }
          />
        </CardBody>
      )}

      <ConfirmDialog
        open={removing != null}
        title={removing?.force ? 'Remove member anyway' : 'Remove member'}
        message={
          removing == null
            ? ''
            : removing.force
              ? <>Remove <strong>{removingLabel}</strong> from this project anyway? {FORCE_REMOVAL_NOTE}</>
              : <>Remove <strong>{removingLabel}</strong> from this project? If the project is restricted, they lose access to it.</>
        }
        confirmLabel={removing?.force ? 'Remove anyway' : 'Remove'}
        destructive
        busy={removeMember.isPending}
        onConfirm={onConfirmRemove}
        onCancel={() => setRemoving(null)}
      />
    </>
  );
}

/** Search users by display name (two characters at least) and add one with the chosen role. */
function AddMember({ projectId }: { projectId: number }) {
  const [term, setTerm] = useState('');
  const [debounced, setDebounced] = useState('');
  const [role, setRole] = useState<ProjectRole>(ProjectRole.Viewer);
  const setMember = useSetProjectMember(projectId);

  useEffect(() => {
    const handle = window.setTimeout(() => setDebounced(term.trim()), 300);
    return () => window.clearTimeout(handle);
  }, [term]);

  const candidates = useMemberCandidates(projectId, debounced);
  const tooShort = debounced.length < MEMBER_SEARCH_MIN_LENGTH;
  const items = candidates.data?.candidates ?? [];

  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center gap-2">
        <Input
          type="search"
          value={term}
          onChange={e => setTerm(e.target.value)}
          placeholder="Add a member: search by display name…"
          aria-label="Search people to add"
          className="max-w-[320px]"
        />
        <span className="text-xs text-text-muted">as</span>
        <Seg ariaLabel="Role for the new member" options={ROLE_OPTIONS} value={String(role)} onChange={x => setRole(toRole(x))} />
      </div>

      {term.trim().length > 0 && tooShort
        ? <span className="text-xs text-text-muted">Type at least {MEMBER_SEARCH_MIN_LENGTH} characters to search.</span>
        : <span className="text-xs text-text-subtle">The search matches display names only; people without one are not found here.</span>}

      {!tooShort && (
        <div className="border border-border rounded-sm max-h-60 overflow-auto" aria-label="People to add">
          {candidates.isLoading && <div className="text-text-muted p-3 text-sm">Searching…</div>}
          {candidates.isError && <div className="text-crit p-3 text-sm">The search failed. Try again in a moment.</div>}
          {!candidates.isLoading && !candidates.isError && items.length === 0 && (
            <div className="text-text-muted p-3 text-sm">No display name matches "{debounced}".</div>
          )}
          {items.map(x => (
            <div key={x.userId} className="flex items-center justify-between gap-2 px-3 py-2 text-sm border-b border-border last:border-b-0">
              <span className="truncate">{userLabel(x.userId, x.displayName)}</span>
              {x.isMember
                ? <span className="text-xs text-text-muted">Already a member</span>
                : !x.canAdd
                  ? <span className="text-xs text-text-muted">Only an Admin can add this user.</span>
                  : (
                    <Button
                      size="sm"
                      icon={<UserPlus />}
                      aria-label={`Add ${userLabel(x.userId, x.displayName)}`}
                      disabled={setMember.isPending}
                      onClick={() => setMember.mutate({ userId: x.userId, role })}
                    >
                      Add
                    </Button>
                  )}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
