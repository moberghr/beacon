import { describe, it, expect, vi, beforeEach } from 'vitest';
import { delay, http, HttpResponse } from 'msw';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { mswServer } from '../../../vitest.setup';
import { renderWithProviders } from '@/test/render';
import { permissionsForRoles, permissionsHandler } from '@/test/permissions';
import { toast } from 'sonner';
import { UserDialog } from './UserDialog';
import type { UserEntry } from './queries';

vi.mock('sonner', () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn() },
}));

const ROLES = [
  { id: 1, name: 'Admin', description: null, level: 3, isSystemRole: true, permission: null },
  { id: 2, name: 'Editor', description: null, level: 2, isSystemRole: true, permission: null },
  { id: 3, name: 'Viewer', description: null, level: 1, isSystemRole: true, permission: null },
  { id: 10, name: 'Auditor', description: null, level: 0, isSystemRole: true, permission: 'Auditor' },
  { id: 11, name: 'SecurityAdmin', description: null, level: 0, isSystemRole: true, permission: 'SecurityAdmin' },
];

function user(overrides: Partial<UserEntry> = {}): UserEntry {
  return {
    id: 7,
    userName: 'bea',
    email: null,
    displayName: 'Bea',
    isInternalUser: true,
    isSuperAdmin: false,
    isEnabled: true,
    lastLoginAt: null,
    roles: [{ id: 3, name: 'Viewer', level: 1 }],
    ...overrides,
  };
}

/** Records the account and role writes; `rolesReply` answers the role write. */
function serve(rolesReply: () => Response = () => new HttpResponse(null, { status: 204 })) {
  const writes = { account: 0, accountBodies: [] as unknown[], roles: [] as unknown[] };
  mswServer.use(
    http.get('*/beacon/api/csrf', () => HttpResponse.json({ token: 'test-token' })),
    http.get('*/beacon/api/users/roles', () => HttpResponse.json({ entries: ROLES })),
    http.put('*/beacon/api/users/7', async ({ request }) => {
      writes.account += 1;
      writes.accountBodies.push(await request.json());
      return new HttpResponse(null, { status: 204 });
    }),
    http.put('*/beacon/api/users/7/roles', async ({ request }) => {
      writes.roles.push(await request.json());
      return rolesReply();
    }),
  );
  return writes;
}

function signedInAs(userName: string, signOutEverywhereEnabled = true) {
  mswServer.use(
    http.get('*/beacon/api/auth/me', () =>
      HttpResponse.json({
        userId: 'ext-1',
        userName,
        displayName: userName,
        email: null,
        isAuthenticated: true,
        roles: [],
        realtimeEnabled: false,
        externalLogin: null,
        signOutEverywhereEnabled,
      }),
    ),
  );
}

const problem = (status: number, detail: string) =>
  HttpResponse.json({ title: 'Refused', status, detail }, { status, headers: { 'Content-Type': 'application/problem+json' } });

function renderEdit(target: UserEntry, onClose = () => {}) {
  renderWithProviders(<UserDialog open user={target} onClose={onClose} />);
  return screen.findByRole('checkbox', { name: 'Auditor' });
}

describe('UserDialog roles', () => {
  beforeEach(() => {
    signedInAs('ada');
  });

  it('lets an Admin assign a functional role, listed apart, and saves only the roles', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    const writes = serve();
    const onClose = vi.fn();

    const auditor = await renderEdit(user(), onClose);
    expect(within(screen.getByRole('group', { name: 'Functional roles' })).getByRole('checkbox', { name: 'Auditor' }))
      .toBe(auditor);
    expect(within(screen.getByRole('group', { name: 'Global roles' })).getByRole('checkbox', { name: 'Viewer' }))
      .toBeChecked();
    await waitFor(() => expect(auditor).toBeEnabled());
    expect(screen.getByRole('checkbox', { name: 'Admin' })).toBeEnabled();

    fireEvent.click(auditor);
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(writes.roles).toEqual([{ roleIds: [3, 10] }]);
    expect(writes.account).toBe(0);
  });

  it('says the Admin role was submitted for approval, not applied, when the workflow holds the grant', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    serve();
    let reads = 0;
    mswServer.use(
      http.get('*/beacon/api/approvals/changes', () => {
        reads += 1;
        // Nothing waits before the save; the user's grant waits after it.
        return HttpResponse.json({
          items: reads === 1 ? [] : [{ id: 61, kind: 6, resourceId: 7, resourceName: 'User 7', status: 0, createdTime: '2026-10-23T10:00:00Z' }],
          totalCount: reads === 1 ? 0 : 1,
          pageCount: 1,
        });
      }),
    );
    const onClose = vi.fn();

    const auditor = await renderEdit(user(), onClose);
    await waitFor(() => expect(auditor).toBeEnabled());
    fireEvent.click(screen.getByRole('checkbox', { name: 'Admin' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(toast.info).toHaveBeenCalledWith(
      expect.stringContaining('Admin role submitted for approval'),
      expect.objectContaining({ action: expect.objectContaining({ label: 'View request' }) }),
    );
  });

  it('offers a UserAdmin the user\'s owned resources, read only once shown', async () => {
    mswServer.use(permissionsHandler({ permissions: ['UserAdmin'] }));
    serve();
    const reads: string[] = [];
    mswServer.use(
      http.get('*/beacon/api/users/7/owned-resources', ({ request }) => {
        reads.push(request.url);
        return HttpResponse.json({ items: [], totalCount: 0, pageCount: 0 });
      }),
    );

    await renderEdit(user());
    const show = await screen.findByRole('button', { name: 'Show owned resources' });
    expect(reads).toHaveLength(0);

    fireEvent.click(show);

    expect(await screen.findByText('None.')).toBeInTheDocument();
    expect(reads).toHaveLength(1);
    expect(screen.getByRole('region', { name: 'Owned resources' })).toBeInTheDocument();
  });

  it('shows a UserAdmin the Admin and functional roles disabled, and the others assignable', async () => {
    mswServer.use(permissionsHandler({ permissions: ['UserAdmin'] }));
    serve();

    const auditor = await renderEdit(user());

    expect(await screen.findByText(/only an admin assigns or removes the admin role and the functional roles/i))
      .toBeInTheDocument();
    expect(auditor).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'SecurityAdmin' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Admin' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Editor' })).toBeEnabled();
  });

  it('keeps the dialog open with the reason when separation of duties refuses the roles (400)', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    serve(() => problem(400, 'Separation of duties: one user cannot hold both Auditor and SecurityAdmin.'));
    const onClose = vi.fn();

    const auditor = await renderEdit(user({ roles: [{ id: 11, name: 'SecurityAdmin', level: 0 }] }), onClose);
    await waitFor(() => expect(auditor).toBeEnabled());
    fireEvent.click(auditor);
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(await screen.findByText('The roles were not saved')).toBeInTheDocument();
    expect(screen.getByText(/one user cannot hold both Auditor and SecurityAdmin/)).toBeInTheDocument();
    expect(onClose).not.toHaveBeenCalled();
  });

  it('says why when the server refuses the role change (403)', async () => {
    mswServer.use(permissionsHandler({ permissions: ['UserAdmin'] }));
    serve(() => problem(403, 'Only an Admin can assign or remove the Admin role or a functional role.'));
    const onClose = vi.fn();

    await renderEdit(user(), onClose);
    const editor = screen.getByRole('checkbox', { name: 'Editor' });
    await waitFor(() => expect(editor).toBeEnabled());
    fireEvent.click(editor);
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(await screen.findByText('You may not make this role change')).toBeInTheDocument();
    expect(screen.getByText(/only an admin can assign or remove the admin role or a functional role/i)).toBeInTheDocument();
    expect(onClose).not.toHaveBeenCalled();
  });

  it('shows a UserAdmin their own account read-only, with a note', async () => {
    signedInAs('bea');
    mswServer.use(permissionsHandler({ permissions: ['UserAdmin'] }));
    const writes = serve();

    await renderEdit(user());

    expect(await screen.findByText('You cannot change your own account or roles; an Admin can.')).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Editor' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Save changes' })).toBeDisabled();
    expect(writes.roles).toEqual([]);
  });

  it('shows a UserAdmin a functional role holder read-only', async () => {
    mswServer.use(permissionsHandler({ permissions: ['UserAdmin'] }));
    serve();

    await renderEdit(user({ roles: [{ id: 10, name: 'Auditor', level: 0 }] }));

    expect(await screen.findByText(/only an admin can change the account of an admin, a super admin or a holder of a functional role/i))
      .toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save changes' })).toBeDisabled();
  });

  it('marks a role an identity provider mapping gave, and keeps it ticked while the mapping still gives it', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    serve();

    const auditor = await renderEdit(user({ roles: [{ id: 3, name: 'Viewer', level: 1, fromIdentityProvider: true, canRemove: false }] }));

    await waitFor(() => expect(auditor).toBeEnabled());
    const viewer = screen.getByRole('checkbox', { name: 'Viewer' });
    expect(viewer).toBeChecked();
    expect(viewer).toBeDisabled();
    expect(screen.getAllByText('Entra')).toHaveLength(1);
    expect(screen.queryByRole('button', { name: 'Remove Viewer anyway' })).not.toBeInTheDocument();
  });

  it('lets an Admin remove a role a mapping still gives anyway, after a confirm that says it may come back', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    const writes = serve();
    const onClose = vi.fn();

    const auditor = await renderEdit(
      user({ roles: [{ id: 3, name: 'Viewer', level: 1, fromIdentityProvider: true, canRemove: false, canForceRemove: true }] }),
      onClose,
    );
    await waitFor(() => expect(auditor).toBeEnabled());
    const viewer = screen.getByRole('checkbox', { name: 'Viewer' });
    expect(viewer).toBeDisabled();

    // Cancelled: nothing changes.
    fireEvent.click(screen.getByRole('button', { name: 'Remove Viewer anyway' }));
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'Remove role anyway' })).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Remove role anyway' })).not.toBeInTheDocument());
    expect(viewer).toBeChecked();

    fireEvent.click(screen.getByRole('button', { name: 'Remove Viewer anyway' }));
    const confirm = await screen.findByRole('dialog', { name: 'Remove role anyway' });
    expect(within(confirm).getByText(/may add it back at the user's next call/i)).toBeInTheDocument();
    fireEvent.click(within(confirm).getByRole('button', { name: 'Remove anyway' }));

    await waitFor(() => expect(viewer).not.toBeChecked());
    expect(viewer).toBeEnabled();
    expect(writes.roles).toEqual([]);

    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(writes.roles).toEqual([{ roleIds: [], force: true }]);
  });

  it('sends no force when a role removed anyway is ticked again before saving', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    const writes = serve();
    const onClose = vi.fn();

    const auditor = await renderEdit(
      user({ roles: [{ id: 3, name: 'Viewer', level: 1, fromIdentityProvider: true, canRemove: false, canForceRemove: true }] }),
      onClose,
    );
    await waitFor(() => expect(auditor).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Remove Viewer anyway' }));
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'Remove role anyway' })).getByRole('button', { name: 'Remove anyway' }));
    const viewer = screen.getByRole('checkbox', { name: 'Viewer' });
    await waitFor(() => expect(viewer).not.toBeChecked());

    fireEvent.click(viewer);
    fireEvent.click(auditor);
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(writes.roles).toEqual([{ roleIds: [3, 10] }]);
  });

  it('lets a role an identity provider mapping gave be removed once no mapping gives it', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    serve();

    const auditor = await renderEdit(user({ roles: [{ id: 3, name: 'Viewer', level: 1, fromIdentityProvider: true, canRemove: true }] }));

    await waitFor(() => expect(auditor).toBeEnabled());
    expect(screen.getByRole('checkbox', { name: 'Viewer' })).toBeEnabled();
    expect(screen.getByText('Entra')).toBeInTheDocument();
  });

  it('marks a role the host application gave, and says who gives it back when an Admin removes it anyway', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    serve();

    const auditor = await renderEdit(user({ roles: [{ id: 3, name: 'Viewer', level: 1, fromHost: true, canRemove: false, canForceRemove: true }] }));

    await waitFor(() => expect(auditor).toBeEnabled());
    expect(screen.getByRole('checkbox', { name: 'Viewer' })).toBeDisabled();
    expect(screen.getByText('Host')).toHaveAttribute('title', "Given by the host application: change the user's access there");
    expect(screen.queryByText('Entra')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Remove Viewer anyway' }));
    const confirm = await screen.findByRole('dialog', { name: 'Remove role anyway' });
    expect(within(confirm).getByText(/the host application gave this role/i)).toBeInTheDocument();
  });

  it('lets an Admin change their own roles', async () => {
    signedInAs('bea');
    mswServer.use(permissionsForRoles(['Admin']));
    serve();

    const auditor = await renderEdit(user());

    await waitFor(() => expect(auditor).toBeEnabled());
    expect(screen.queryByText(/you cannot change your own account/i)).not.toBeInTheDocument();
  });

  it('offers a UserAdmin creating a user neither the Admin role nor a functional role', async () => {
    mswServer.use(permissionsHandler({ permissions: ['UserAdmin'] }));
    serve();

    renderWithProviders(<UserDialog open user={null} onClose={() => {}} />);

    const auditor = await screen.findByRole('checkbox', { name: 'Auditor' });
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'Viewer' })).toBeEnabled());
    expect(auditor).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Admin' })).toBeDisabled();
  });
});

describe('UserDialog sign-in identity', () => {
  beforeEach(() => {
    signedInAs('ada');
  });

  it('offers a UserAdmin only external users to add, and says why', async () => {
    mswServer.use(permissionsHandler({ permissions: ['UserAdmin'] }));
    serve();

    renderWithProviders(<UserDialog open user={null} onClose={() => {}} />);

    expect(await screen.findByRole('textbox', { name: /External ID/ })).toBeInTheDocument();
    expect(screen.getByText(/only an admin creates internal users, who sign in with a password set here/i)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Internal user' })).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/Password/)).not.toBeInTheDocument();
  });

  it('offers an Admin internal and external users to add', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    serve();

    renderWithProviders(<UserDialog open user={null} onClose={() => {}} />);

    expect(await screen.findByRole('button', { name: 'Internal user' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'External user' })).toBeInTheDocument();
    expect(screen.getByLabelText(/Password/)).toBeInTheDocument();
    expect(screen.queryByText(/only an admin creates internal users/i)).not.toBeInTheDocument();
  });

  it('shows a UserAdmin the user name and e-mail address read-only, and sends them unchanged', async () => {
    mswServer.use(permissionsHandler({ permissions: ['UserAdmin'] }));
    const writes = serve();
    const onClose = vi.fn();

    await renderEdit(user({ email: 'bea@example.test' }), onClose);

    const userName = screen.getByRole('textbox', { name: /^Username/ });
    const email = screen.getByRole('textbox', { name: /^Email/ });
    expect(userName).toBeDisabled();
    expect(userName).toHaveValue('bea');
    expect(email).toBeDisabled();
    expect(email).toHaveValue('bea@example.test');
    expect(screen.getByText('Only an Admin changes the user name or e-mail address a user signs in with.')).toBeInTheDocument();

    const displayName = screen.getByRole('textbox', { name: /^Display name/ });
    expect(displayName).toBeEnabled();
    fireEvent.change(displayName, { target: { value: 'Bea B' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(writes.accountBodies).toEqual([
      { userName: 'bea', email: 'bea@example.test', displayName: 'Bea B', isEnabled: true },
    ]);
  });

  it('lets an Admin change the user name and e-mail address', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    const writes = serve();
    const onClose = vi.fn();

    const auditor = await renderEdit(user(), onClose);
    await waitFor(() => expect(auditor).toBeEnabled());

    const userName = screen.getByRole('textbox', { name: /^Username/ });
    const email = screen.getByRole('textbox', { name: /^Email/ });
    expect(userName).toBeEnabled();
    expect(email).toBeEnabled();
    expect(screen.queryByText(/only an admin changes the user name/i)).not.toBeInTheDocument();

    fireEvent.change(userName, { target: { value: 'bea-renamed' } });
    fireEvent.change(email, { target: { value: 'bea@example.test' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(writes.accountBodies).toEqual([
      { userName: 'bea-renamed', email: 'bea@example.test', displayName: 'Bea', isEnabled: true },
    ]);
  });
});

describe('UserDialog roles query', () => {
  beforeEach(() => {
    signedInAs('ada');
    mswServer.use(permissionsForRoles(['Admin']));
  });

  it('says the roles are loading while they load, not that there are none', async () => {
    mswServer.use(
      http.get('*/beacon/api/users/roles', async () => {
        await delay('infinite');
        return HttpResponse.json({ entries: ROLES });
      }),
    );

    renderWithProviders(<UserDialog open user={null} onClose={() => {}} />);

    expect(await screen.findByText('Loading roles')).toBeInTheDocument();
    expect(screen.queryByText('No roles available.')).not.toBeInTheDocument();
  });

  it('says the roles could not be loaded, and loads them on retry', async () => {
    let calls = 0;
    mswServer.use(
      http.get('*/beacon/api/users/roles', () => {
        calls += 1;
        return calls === 1
          ? HttpResponse.json({ title: 'Failed', status: 500 }, { status: 500 })
          : HttpResponse.json({ entries: ROLES });
      }),
    );

    renderWithProviders(<UserDialog open user={user()} onClose={() => {}} />);

    expect(await screen.findByText('The roles could not be loaded.')).toBeInTheDocument();
    expect(screen.queryByText('No roles available.')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByRole('checkbox', { name: 'Auditor' })).toBeInTheDocument();
  });

  it('says there are no roles only when the server lists none', async () => {
    mswServer.use(http.get('*/beacon/api/users/roles', () => HttpResponse.json({ entries: [] })));

    renderWithProviders(<UserDialog open user={null} onClose={() => {}} />);

    expect(await screen.findByText('No roles available.')).toBeInTheDocument();
  });
});

describe('UserDialog sign out everywhere', () => {
  beforeEach(() => {
    signedInAs('ada');
  });

  it('signs every session of the user out, and changes nothing else', async () => {
    mswServer.use(permissionsForRoles(['Admin']));
    const writes = serve();
    let signOuts = 0;
    mswServer.use(
      http.post('*/beacon/api/users/7/sign-out-everywhere', () => {
        signOuts += 1;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const onClose = vi.fn();

    await renderEdit(user(), onClose);
    const button = screen.getByRole('button', { name: 'Sign out everywhere' });
    await waitFor(() => expect(button).toBeEnabled());
    fireEvent.click(button);

    await waitFor(() => expect(signOuts).toBe(1));
    expect(writes.account).toBe(0);
    expect(writes.roles).toEqual([]);
    expect(onClose).not.toHaveBeenCalled();
  });

  it.each(['Admin', 'UserAdmin'])('is not offered to a %s whose session is the host\'s, which Beacon cannot end', async caller => {
    signedInAs('ada', false);
    mswServer.use(caller === 'Admin' ? permissionsForRoles(['Admin']) : permissionsHandler({ permissions: ['UserAdmin'] }));
    serve();

    await renderEdit(user());

    await waitFor(() => expect(screen.getByRole('button', { name: 'Save changes' })).toBeEnabled());
    expect(screen.queryByRole('button', { name: 'Sign out everywhere' })).not.toBeInTheDocument();
  });

  it('is not offered to a UserAdmin for a user only an Admin may change', async () => {
    mswServer.use(permissionsHandler({ permissions: ['UserAdmin'] }));
    serve();

    await renderEdit(user({ roles: [{ id: 10, name: 'Auditor', level: 0 }] }));

    await screen.findByText(/only an admin can change the account of an admin/i);
    expect(screen.getByRole('button', { name: 'Sign out everywhere' })).toBeDisabled();
  });
});
