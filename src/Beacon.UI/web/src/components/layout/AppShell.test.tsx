import { fireEvent, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Route, Routes } from 'react-router-dom';
import { renderWithProviders } from '@/test/render';
import { functionalOnly, permissionsHandler } from '@/test/permissions';
import { stubViewportWidth } from '@/test/viewport';
import { mswServer } from '../../../vitest.setup';
import { AppShell } from './AppShell';

vi.mock('./Sidebar', () => ({ Sidebar: () => null }));
vi.mock('@/lib/useHubInvalidations', () => ({ useHubInvalidations: () => {} }));

function renderAt(path: string) {
  return renderWithProviders(
    <Routes>
      <Route element={<AppShell />}>
        <Route path="*" element={<span>page content</span>} />
      </Route>
    </Routes>,
    { initialEntries: [path] },
  );
}

describe('AppShell', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('makes the page inert while the menu drawer is open on a phone, and usable again when it closes', async () => {
    stubViewportWidth(400);
    mswServer.use(permissionsHandler({ isAdmin: true }));
    renderAt('/queries');
    expect(await screen.findByText('page content')).toBeInTheDocument();
    const main = screen.getByRole('main');
    expect(main).not.toHaveAttribute('inert');

    fireEvent.click(screen.getByRole('button', { name: 'Open menu' }));
    expect(main).toHaveAttribute('inert');
    expect(screen.getByRole('dialog', { name: 'Menu' })).toBeInTheDocument();

    fireEvent.keyDown(document, { key: 'Escape' });
    expect(main).not.toHaveAttribute('inert');
    expect(screen.queryByRole('dialog', { name: 'Menu' })).not.toBeInTheDocument();
  });

  it('leaves the page usable beside the sidebar on a wider screen', async () => {
    stubViewportWidth(1280);
    mswServer.use(permissionsHandler({ isAdmin: true }));
    renderAt('/queries');
    expect(await screen.findByText('page content')).toBeInTheDocument();
    expect(screen.getByRole('main')).not.toHaveAttribute('inert');
  });

  it('shows a user with functional roles only the notice on a page of project data', async () => {
    mswServer.use(functionalOnly('Auditor'));

    renderAt('/queries');

    expect(await screen.findByText('Project data needs a Viewer or Editor role')).toBeInTheDocument();
    expect(screen.queryByText('page content')).not.toBeInTheDocument();
  });

  it('shows such a user the pages their permission opens, and a reader every page', async () => {
    mswServer.use(functionalOnly('Auditor'));
    const { unmount } = renderAt('/api-keys');
    expect(await screen.findByText('page content')).toBeInTheDocument();
    unmount();

    mswServer.use(permissionsHandler());
    renderAt('/queries');
    expect(await screen.findByText('page content')).toBeInTheDocument();
  });

  it('opens the command palette on Ctrl+K and closes it on Escape', async () => {
    mswServer.use(permissionsHandler({ isAdmin: true }));
    renderAt('/queries');
    expect(await screen.findByText('page content')).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: 'Search or jump to' })).not.toBeInTheDocument();

    fireEvent.keyDown(document, { key: 'k', ctrlKey: true });
    const palette = screen.getByRole('dialog', { name: 'Search or jump to' });
    expect(screen.getByRole('combobox')).toHaveFocus();

    fireEvent.keyDown(palette, { key: 'Escape' });
    expect(screen.queryByRole('dialog', { name: 'Search or jump to' })).not.toBeInTheDocument();
  });

  it('gives keyboard users a link that skips to the page', async () => {
    mswServer.use(permissionsHandler({ isAdmin: true }));
    renderAt('/queries');
    expect(await screen.findByRole('link', { name: 'Skip to the page' })).toHaveAttribute('href', '#main');
    expect(screen.getByRole('main')).toHaveAttribute('id', 'main');
  });
});
