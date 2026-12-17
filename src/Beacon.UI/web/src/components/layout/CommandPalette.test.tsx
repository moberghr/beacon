import { fireEvent, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { http, HttpResponse } from 'msw';
import { Route, Routes, useLocation } from 'react-router-dom';
import { mswServer } from '../../../vitest.setup';
import { renderWithProviders } from '@/test/render';
import { permissionsForRoles } from '@/test/permissions';
import { Dialog } from '@/components/ui/Dialog';
import { CommandPalette } from './CommandPalette';

function signedInAs(roles: string[]) {
  mswServer.use(
    http.get('*/beacon/api/auth/me', () =>
      HttpResponse.json({
        userId: 'u1',
        displayName: 'Tester',
        email: null,
        isAuthenticated: true,
        roles,
        realtimeEnabled: false,
        externalLogin: null,
        signOutEverywhereEnabled: true,
      }),
    ),
    permissionsForRoles(roles),
  );
}

function Where() {
  return <span data-testid="where">{useLocation().pathname}</span>;
}

function renderPalette(onClose = vi.fn()) {
  renderWithProviders(
    <Routes>
      <Route
        path="*"
        element={
          <>
            <Where />
            <CommandPalette open onClose={onClose} />
          </>
        }
      />
    </Routes>,
    { initialEntries: ['/home'] },
  );
  return onClose;
}

describe('CommandPalette', () => {
  afterEach(() => {
    window.localStorage.clear();
    delete document.documentElement.dataset.theme;
    delete document.documentElement.dataset.density;
  });

  it('closes on Escape without closing a dialog behind it', async () => {
    signedInAs(['Viewer']);
    const closePalette = vi.fn();
    const closeDialog = vi.fn();
    renderWithProviders(
      <>
        <Dialog open onClose={closeDialog} title="Behind">
          <button type="button">Inside</button>
        </Dialog>
        <CommandPalette open onClose={closePalette} />
      </>,
      { initialEntries: ['/home'] },
    );

    fireEvent.keyDown(screen.getByRole('combobox'), { key: 'Escape' });

    expect(closePalette).toHaveBeenCalledTimes(1);
    expect(closeDialog).not.toHaveBeenCalled();
  });

  it('writes the row density on the root element, where native tables read it', async () => {
    signedInAs(['Viewer']);
    renderPalette();

    fireEvent.click(await screen.findByRole('option', { name: /Use compact rows in lists/ }));

    expect(document.documentElement.dataset.density).toBe('compact');
  });

  it('lists the pages the user can open and leaves out the ones they cannot', async () => {
    signedInAs(['Viewer']);
    renderPalette();

    const list = screen.getByRole('listbox');
    expect(await within(list).findByRole('option', { name: /Queries/ })).toBeInTheDocument();
    expect(within(list).getByRole('option', { name: /About/ })).toBeInTheDocument();
    expect(within(list).queryByRole('option', { name: /User Management/ })).not.toBeInTheDocument();
  });

  it('filters as the user types and opens the chosen page on Enter', async () => {
    signedInAs(['Admin']);
    const onClose = renderPalette();
    await screen.findByRole('option', { name: /User Management/ });

    const input = screen.getByRole('combobox');
    fireEvent.change(input, { target: { value: 'user' } });
    const options = screen.getAllByRole('option');
    expect(options[0]).toHaveTextContent('User Management');
    expect(options[0]).toHaveAttribute('aria-selected', 'true');

    fireEvent.keyDown(input, { key: 'Enter' });
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(screen.getByTestId('where')).toHaveTextContent('/users');
  });

  it('moves the selection with the arrow keys and wraps around', async () => {
    signedInAs(['Viewer']);
    renderPalette();
    await screen.findByRole('option', { name: /Queries/ });
    const input = screen.getByRole('combobox');

    fireEvent.keyDown(input, { key: 'ArrowUp' });
    const options = screen.getAllByRole('option');
    expect(options[options.length - 1]).toHaveAttribute('aria-selected', 'true');
    expect(input).toHaveAttribute('aria-activedescendant', options[options.length - 1].id);

    fireEvent.keyDown(input, { key: 'ArrowDown' });
    expect(options[0]).toHaveAttribute('aria-selected', 'true');
  });

  it('says so when nothing matches', async () => {
    signedInAs(['Viewer']);
    renderPalette();
    await screen.findByRole('option', { name: /Queries/ });

    fireEvent.change(screen.getByRole('combobox'), { target: { value: 'zzzz' } });
    expect(screen.queryByRole('option')).not.toBeInTheDocument();
    expect(screen.getByText('No page or action matches “zzzz”.')).toBeInTheDocument();
  });

  it('switches the theme from an action', async () => {
    signedInAs(['Viewer']);
    const onClose = renderPalette();

    fireEvent.click(await screen.findByRole('option', { name: 'Use the dark theme' }));
    expect(document.documentElement.dataset.theme).toBe('dark');
    expect(onClose).toHaveBeenCalledTimes(1);
  });
});
