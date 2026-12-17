import { focusManager } from '@tanstack/react-query';
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { McpCallerGrantsEditor } from './McpCallerGrantsEditor';
import { renderWithProviders } from '@/test/render';
import { mswServer } from '../../../vitest.setup';

const GROUP = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';

const GRANTS = {
  canEdit: true,
  version: 41,
  manageMembership: 'Managed',
  configured: {
    groupProjects: [{ key: 'Mcp.Finance', projectIds: [12] }],
    accessMappings: [{ key: 'Mcp.Finance', globalRole: 'Viewer', projects: [{ projectId: '12', role: 'Editor' }] }],
  },
  stored: {
    groupProjects: [{ key: 'Mcp.Sales', projectIds: [1] }],
    accessMappings: [{ key: GROUP, globalRole: null, projects: [{ projectId: '2', role: 'Viewer' }] }],
  },
};

/** Serves the grants and records what a save sends. */
function serve(grants: unknown) {
  const saved: unknown[] = [];
  mswServer.use(
    http.get('*/beacon/api/mcp/settings/callers/grants', () => HttpResponse.json(grants as Record<string, unknown>)),
    http.put('*/beacon/api/mcp/settings/callers/grants', async ({ request }) => {
      saved.push(await request.json());
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return saved;
}

describe('McpCallerGrantsEditor', () => {
  it('shows the deployment entries read only and the stored ones editable for an Admin', async () => {
    serve(GRANTS);
    renderWithProviders(<McpCallerGrantsEditor />);

    const projects = within(await screen.findByRole('region', { name: 'Projects by app role or group' }));
    expect(projects.getByText('Mcp.Finance')).toBeInTheDocument();
    expect(projects.getByText('Deployment')).toBeInTheDocument();
    expect(projects.getByText('Project 12')).toBeInTheDocument();
    expect(projects.getByRole('textbox', { name: /projects grant 1/ })).toHaveValue('Mcp.Sales');

    const mappings = within(screen.getByRole('region', { name: 'Access mappings' }));
    expect(mappings.getByText('Global role: Viewer')).toBeInTheDocument();
    expect(mappings.getByRole('textbox', { name: /access mapping 1/ })).toHaveValue(GROUP);
    expect(mappings.getByRole('combobox', { name: 'Role in Project 2 of access mapping 1' })).toHaveValue('Viewer');

    expect(screen.getByRole('button', { name: 'Save grants' })).toBeDisabled();
  });

  it('saves the stored grants as a whole: a changed role, a picked project and a new entry', async () => {
    const saved = serve(GRANTS);
    renderWithProviders(<McpCallerGrantsEditor />);

    fireEvent.change(await screen.findByRole('combobox', { name: 'Role in Project 2 of access mapping 1' }), {
      target: { value: 'Editor' },
    });
    fireEvent.change(screen.getByRole('combobox', { name: 'Global role of access mapping 1' }), {
      target: { value: 'Viewer' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Add projects grant' }));
    fireEvent.change(screen.getByRole('textbox', { name: /projects grant 2/ }), { target: { value: 'Mcp.Legal' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add a project to projects grant 2' }));
    fireEvent.click(await screen.findByRole('option', { name: /Beta Pipeline/ }));

    fireEvent.click(screen.getByRole('button', { name: 'Save grants' }));

    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toEqual({
      expectedVersion: 41,
      groupProjects: [
        { key: 'Mcp.Sales', projectIds: [1] },
        { key: 'Mcp.Legal', projectIds: [2] },
      ],
      accessMappings: [{ key: GROUP, globalRole: 'Viewer', projects: [{ projectId: '2', role: 'Editor' }] }],
    });
  });

  it('warns before a save that removes a mapping while memberships are managed', async () => {
    const saved = serve(GRANTS);
    renderWithProviders(<McpCallerGrantsEditor />);

    const mapping = within(await screen.findByRole('group', { name: 'Access mapping 1' }));
    fireEvent.click(mapping.getByRole('button', { name: 'Remove' }));

    expect(screen.getByText('Removing a mapping takes access away')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Discard changes' }));

    expect(screen.queryByText('Removing a mapping takes access away')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save grants' })).toBeDisabled();
    expect(saved).toHaveLength(0);
  });

  it('keeps unsaved edits and says so when the stored grants change underneath', async () => {
    serve(GRANTS);
    renderWithProviders(<McpCallerGrantsEditor />);
    fireEvent.change(await screen.findByRole('textbox', { name: /projects grant 1/ }), { target: { value: 'Mcp.Edited' } });

    serve({ ...GRANTS, version: 42, stored: { groupProjects: [], accessMappings: [] } });
    // Coming back to the window reads the grants again.
    act(() => {
      focusManager.setFocused(false);
      focusManager.setFocused(true);
    });

    expect(await screen.findByText('The stored grants changed while you were editing')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /projects grant 1/ })).toHaveValue('Mcp.Edited');
  });

  it('says how many stored grants could not be read', async () => {
    serve({ ...GRANTS, unreadableEntries: 2 });
    renderWithProviders(<McpCallerGrantsEditor />);

    expect(await screen.findByText('2 stored grants could not be read')).toBeInTheDocument();
  });

  it('refuses an answer without the stored grants instead of showing none', async () => {
    serve({ canEdit: true, manageMembership: 'Off', configured: { groupProjects: [], accessMappings: [] } });
    renderWithProviders(<McpCallerGrantsEditor />);

    expect(await screen.findByText('The caller grants could not be loaded')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save grants' })).not.toBeInTheDocument();
  });

  it('is read only for anyone but an Admin', async () => {
    serve({ ...GRANTS, canEdit: false, manageMembership: 'Off' });
    renderWithProviders(<McpCallerGrantsEditor />);

    const projects = within(await screen.findByRole('region', { name: 'Projects by app role or group' }));
    expect(projects.getByText('Mcp.Sales')).toBeInTheDocument();
    expect(projects.getByText('Stored')).toBeInTheDocument();
    expect(screen.getByText('Only an Admin can add or change stored grants.')).toBeInTheDocument();
    expect(screen.getByText(/Not applied/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save grants' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add access mapping' })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
  });

  it('shows a failure instead of an empty list', async () => {
    mswServer.use(http.get('*/beacon/api/mcp/settings/callers/grants', () => new HttpResponse(null, { status: 500 })));
    renderWithProviders(<McpCallerGrantsEditor />);

    expect(
      await screen.findByText('The caller grants could not be loaded', undefined, { timeout: 5000 }),
    ).toBeInTheDocument();
  });
});
