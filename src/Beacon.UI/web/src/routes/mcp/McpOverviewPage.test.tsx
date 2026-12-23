import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { renderWithProviders } from '@/test/render';
import { permissionsHandler } from '@/test/permissions';
import { mswServer } from '../../../vitest.setup';
import McpOverviewPage from './McpOverviewPage';

const OVERVIEW = {
  builtInTools: [
    { name: 'get_context', title: 'Project Overview' },
    { name: 'search', title: 'Search Catalog' },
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

    const queries = within(await screen.findByRole('region', { name: /Saved queries exposed as tools/ }));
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

  it('leaves the saved queries out in gateway mode, which serves no saved-query tools', async () => {
    const savedQueryRequests: string[] = [];
    serve({ isAdmin: true, gatewayMode: true });
    mswServer.use(
      http.get('*/beacon/api/mcp/overview/saved-queries', ({ request }) => {
        savedQueryRequests.push(request.url);
        return HttpResponse.json({ items: QUERIES, totalCount: 2, pageCount: 1 });
      }),
    );

    renderWithProviders(<McpOverviewPage />);

    expect(await screen.findByText('get_context')).toBeInTheDocument();
    expect(await screen.findByRole('region', { name: /Host endpoint tools/ })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /Saved queries exposed as tools/ })).not.toBeInTheDocument();
    expect(savedQueryRequests).toEqual([]);
  });

  it('narrows the exposed queries to the project picked, states the named-tool rule, and clears back to all projects', async () => {
    const savedQueryRequests: URL[] = [];
    serve({ canRead: true });
    mswServer.use(
      http.get('*/beacon/api/mcp/overview/saved-queries', ({ request }) => {
        const url = new URL(request.url);
        savedQueryRequests.push(url);
        return url.searchParams.get('projectId') === '1'
          ? HttpResponse.json({ items: [QUERIES[0]], totalCount: 1, pageCount: 1 })
          : HttpResponse.json({ items: QUERIES, totalCount: 2, pageCount: 1 });
      }),
    );

    renderWithProviders(<McpOverviewPage />);
    const queries = within(await screen.findByRole('region', { name: /Saved queries exposed as tools/ }));
    expect(await queries.findByText('q_open_invoices')).toBeInTheDocument();

    fireEvent.click(queries.getByRole('button', { name: 'Project of the saved-query tools' }));
    fireEvent.click(await screen.findByRole('option', { name: 'Acme Analytics' }));

    await waitFor(() => expect(queries.queryByText('q_open_invoices')).not.toBeInTheDocument());
    expect(queries.getByText('q_daily_orders')).toBeInTheDocument();
    expect(savedQueryRequests.at(-1)?.searchParams.get('projectId')).toBe('1');
    // One project's count does not decide it: the server counts an agent's tools across all its projects.
    expect(queries.getByText(/until its projects together reach more than 1 saved-query tools/)).toBeInTheDocument();
    expect(queries.queryByText(/More than 1 are exposed/)).not.toBeInTheDocument();

    fireEvent.click(queries.getByRole('button', { name: 'Project of the saved-query tools' }));
    fireEvent.click(await screen.findByRole('option', { name: 'All projects' }));

    expect(await queries.findByText('q_open_invoices')).toBeInTheDocument();
    expect(savedQueryRequests.at(-1)?.searchParams.has('projectId')).toBe(false);
  });

  it('names the project a shared link chose, and says why no tool reaches it', async () => {
    const projectLookups: string[] = [];
    serve({ canRead: true });
    mswServer.use(
      http.get('*/beacon/api/mcp/overview/saved-queries', () => HttpResponse.json({ items: [], totalCount: 0, pageCount: 0 })),
      http.get('*/beacon/api/projects/:id', ({ params }) => {
        projectLookups.push(String(params.id));
        return HttpResponse.json({ project: { id: 7, name: 'Finance', description: null } });
      }),
    );

    renderWithProviders(<McpOverviewPage />, { initialEntries: ['/mcp-overview?queriesProjectId=7'] });

    const queries = within(await screen.findByRole('region', { name: /Saved queries exposed as tools/ }));
    expect(await queries.findByText('No saved-query tool reaches this project')).toBeInTheDocument();
    expect(queries.getByText(/linked to the project, enabled and not a migration write target/)).toBeInTheDocument();
    await waitFor(() => expect(queries.getByRole('button', { name: 'Project of the saved-query tools' })).toHaveTextContent('Finance'));
    expect(projectLookups).toEqual(['7']);
  });
});
