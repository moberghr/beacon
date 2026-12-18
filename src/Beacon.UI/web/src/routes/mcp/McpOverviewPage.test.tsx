import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { renderWithProviders } from '@/test/render';
import { permissionsHandler } from '@/test/permissions';
import { mswServer } from '../../../vitest.setup';
import McpOverviewPage from './McpOverviewPage';

const OVERVIEW = {
  builtInTools: [
    { name: 'get_context', description: 'Project Overview' },
    { name: 'search', description: 'Search Catalog' },
  ],
  savedQueryNamedToolLimit: 1,
};

const QUERIES = [
  { queryId: 4, name: 'Daily orders', toolName: 'q_daily_orders', description: 'Orders of one day.', hasRunnableVersion: true },
  { queryId: 5, name: 'Open invoices', toolName: 'q_open_invoices', description: null, hasRunnableVersion: false },
];

function serve(permissions: Parameters<typeof permissionsHandler>[0], hostToolRequests: string[] = []) {
  mswServer.use(
    permissionsHandler(permissions),
    http.get('*/beacon/api/mcp/overview', () => HttpResponse.json(OVERVIEW)),
    http.get('*/beacon/api/mcp/overview/saved-queries', () => HttpResponse.json({ items: QUERIES, totalCount: 2, pageCount: 1 })),
    http.get('*/beacon/api/mcp/host-tools', ({ request }) => {
      hostToolRequests.push(request.url);
      return HttpResponse.json({ enabled: false, inventory: null });
    }),
  );
  return hostToolRequests;
}

describe('McpOverviewPage', () => {
  it('lists the built-in tools and the exposed queries with whether their active version is approved', async () => {
    serve({ canRead: true });

    renderWithProviders(<McpOverviewPage />);

    const builtIn = within(await screen.findByRole('region', { name: /Built-in tools/ }));
    expect(await builtIn.findByText('get_context')).toBeInTheDocument();
    expect(builtIn.getByText('Search Catalog')).toBeInTheDocument();

    const queries = within(screen.getByRole('region', { name: /Saved queries exposed as tools/ }));
    const approved = (await queries.findByText('q_daily_orders')).closest('[role="row"]') as HTMLElement;
    expect(within(approved).getByText('Yes')).toBeInTheDocument();
    expect(await within(approved).findByRole('link', { name: 'Daily orders' })).toHaveAttribute('href', '/queries/4');
    const waiting = queries.getByText('q_open_invoices').closest('[role="row"]') as HTMLElement;
    expect(within(waiting).getByText('Waiting')).toBeInTheDocument();
    expect(queries.getByText(/More than 1 are exposed, so agents find them through search_saved_queries/)).toBeInTheDocument();
  });

  it('shows the host endpoint tools to a SecurityAdmin only', async () => {
    const withoutPermission = serve({ canRead: true });
    const { unmount } = renderWithProviders(<McpOverviewPage />);
    await screen.findByText('q_daily_orders');
    expect(screen.queryByRole('region', { name: /Host endpoint tools/ })).not.toBeInTheDocument();
    expect(withoutPermission).toEqual([]);
    unmount();

    serve({ permissions: ['SecurityAdmin'] });
    renderWithProviders(<McpOverviewPage />);

    const host = within(await screen.findByRole('region', { name: /Host endpoint tools/ }));
    expect(await host.findByText('This host exposes no endpoint tools')).toBeInTheDocument();
  });

  it('names the queries without a link in gateway mode, which serves no query pages', async () => {
    serve({ isAdmin: true, gatewayMode: true });

    renderWithProviders(<McpOverviewPage />);

    expect(await screen.findByText('Daily orders')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Daily orders' })).not.toBeInTheDocument();
  });
});
