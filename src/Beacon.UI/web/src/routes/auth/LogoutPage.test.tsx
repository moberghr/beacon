import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { http, HttpResponse } from 'msw';
import { render } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { mswServer } from '../../../vitest.setup';
import { redirectToExternalLogout } from '@/auth/externalLogin';
import LogoutPage from './LogoutPage';

const disconnectBeaconHub = vi.fn(() => Promise.resolve());
vi.mock('@/lib/useHubEvent', () => ({
  disconnectBeaconHub: () => disconnectBeaconHub(),
}));

vi.mock('@/auth/externalLogin', async importOriginal => ({
  ...(await importOriginal<typeof import('@/auth/externalLogin')>()),
  redirectToExternalLogout: vi.fn(),
}));

function countLogouts() {
  const calls = { count: 0 };
  mswServer.use(
    http.get('*/beacon/api/csrf', () => new HttpResponse(null, { status: 204 })),
    http.post('*/beacon/api/auth/logout', () => {
      calls.count += 1;
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return calls;
}

function renderLogout(state?: unknown) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[{ pathname: '/logout', state }]}>
        <Routes>
          <Route path="/logout" element={<LogoutPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('LogoutPage', () => {
  it('asks for a click when reached from outside the app, and signs out only then', async () => {
    const calls = countLogouts();

    renderLogout();

    const confirm = await screen.findByRole('button', { name: /sign out/i });
    expect(calls.count).toBe(0);

    fireEvent.click(confirm);

    await waitFor(() => expect(calls.count).toBe(1));
    expect(await screen.findByText(/session has been cleared/i)).toBeInTheDocument();
  });

  it('sends the antiforgery token the server requires with the sign-out request', async () => {
    document.cookie = 'XSRF-TOKEN=logout-token; path=/';
    const tokens: Array<string | null> = [];
    mswServer.use(
      http.post('*/beacon/api/auth/logout', ({ request }) => {
        tokens.push(request.headers.get('X-XSRF-TOKEN'));
        return new HttpResponse(null, { status: 204 });
      }),
    );

    try {
      renderLogout({ fromApp: true });

      await waitFor(() => expect(tokens).toEqual(['logout-token']));
    } finally {
      document.cookie = 'XSRF-TOKEN=; path=/; expires=Thu, 01 Jan 1970 00:00:00 GMT';
    }
  });

  it('signs out at once when the app itself sent the user here', async () => {
    const calls = countLogouts();

    renderLogout({ fromApp: true });

    await waitFor(() => expect(calls.count).toBe(1));
    expect(screen.queryByRole('button', { name: /sign out/i })).toBeNull();
  });

  it('sends the browser to the host\'s sign-out page when the host owns the session', async () => {
    const calls = countLogouts();
    mswServer.use(
      http.get('*/beacon/api/auth/me', () =>
        HttpResponse.json({
          isAuthenticated: true,
          externalLogin: { loginUrl: '/account/login', returnUrlParameter: 'returnUrl', logoutUrl: '/account/logout' },
        }),
      ),
    );

    renderLogout({ fromApp: true });

    await waitFor(() => expect(redirectToExternalLogout).toHaveBeenCalledWith('/account/logout'));
    expect(calls.count).toBe(0);
    expect(screen.queryByText(/session has been cleared/i)).toBeNull();
  });

  it('still ends the Beacon session when the current user cannot be read', async () => {
    const calls = countLogouts();
    mswServer.use(http.get('*/beacon/api/auth/me', () => new HttpResponse(null, { status: 500 })));

    renderLogout({ fromApp: true });

    await waitFor(() => expect(calls.count).toBe(1));
  });

  it('stops the realtime connection once signed out', async () => {
    disconnectBeaconHub.mockClear();
    const calls = countLogouts();

    renderLogout({ fromApp: true });

    await waitFor(() => expect(disconnectBeaconHub).toHaveBeenCalledTimes(1));
    expect(calls.count).toBe(1);
  });
});
