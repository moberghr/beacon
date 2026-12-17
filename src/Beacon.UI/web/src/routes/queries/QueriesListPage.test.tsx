import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { http, HttpResponse } from 'msw';
import { useLocation, useNavigate } from 'react-router-dom';
import { mswServer } from '../../../vitest.setup';
import { DatabaseEngineType } from '@/lib/enums';
import { formatDateTime, formatRelativeTime } from '@/lib/format';
import { renderWithProviders } from '@/test/render';
import { stubViewportWidth } from '@/test/viewport';
import QueriesListPage from './QueriesListPage';

const fiveMinutesAgo = new Date(Date.now() - 5 * 60_000).toISOString();

const dailyOrders = {
  queryId: 1,
  name: 'Daily orders',
  description: 'Orders per region, yesterday',
  createdTime: '2026-11-02T08:00:00Z',
  subscriptionsCount: 3,
  folderId: 7,
  folderPath: 'Finance/Daily',
  aiActorId: null,
  aiActorName: null,
  steps: [
    {
      stepId: 11,
      stepOrder: 1,
      name: 'Count orders',
      sqlValue: 'SELECT region, COUNT(*) FROM orders GROUP BY region',
      dataSourceName: 'Warehouse',
      databaseEngineType: DatabaseEngineType.PostgreSQL,
    },
  ],
  recentRuns: ['ok', 'ok', 'ok', 'ok', 'ok', 'ok', 'ok', 'ok', 'ok', 'warn', 'ok', 'crit'],
  averageExecutionMs: 38,
  lastRunTime: fiveMinutesAgo,
};

const revenueJoin = {
  queryId: 2,
  name: 'Revenue join',
  description: null,
  createdTime: '2026-10-01T08:00:00Z',
  subscriptionsCount: 0,
  folderId: null,
  folderPath: null,
  aiActorId: 4,
  aiActorName: 'Revenue watcher',
  steps: [
    {
      stepId: 21,
      stepOrder: 1,
      name: 'Revenue',
      sqlValue: 'SELECT account_id, SUM(amount) FROM payments GROUP BY account_id',
      dataSourceName: 'Warehouse',
      databaseEngineType: DatabaseEngineType.PostgreSQL,
    },
    {
      stepId: 22,
      stepOrder: 2,
      name: 'Accounts',
      sqlValue: 'SELECT id, name FROM dbo.accounts',
      dataSourceName: 'CRM',
      databaseEngineType: DatabaseEngineType.MSSQL,
    },
  ],
  recentRuns: [],
  averageExecutionMs: null,
  lastRunTime: null,
};

function serveQueries(items: unknown[]) {
  const requests: URL[] = [];
  mswServer.use(
    http.get('*/beacon/api/queries', ({ request }) => {
      const url = new URL(request.url);
      requests.push(url);
      const term = url.searchParams.get('searchTerm');
      const matching = term ? [] : items;
      return HttpResponse.json({ items: matching, totalCount: matching.length, pageCount: matching.length ? 1 : 0 });
    }),
  );
  return requests;
}

function LocationProbe() {
  const location = useLocation();
  const navigate = useNavigate();
  return (
    <>
      <output data-testid="location">{`${location.pathname}${location.search}`}</output>
      <button type="button" onClick={() => navigate(-1)}>
        Browser back
      </button>
    </>
  );
}

function renderPage(entry = '/queries') {
  return renderWithProviders(
    <>
      <QueriesListPage />
      <LocationProbe />
    </>,
    { initialEntries: [entry] },
  );
}

function rowFor(name: string): HTMLElement {
  return screen.getByRole('link', { name }).closest('[role="row"]') as HTMLElement;
}

const location = () => screen.getByTestId('location').textContent;

describe('QueriesListPage', () => {
  // Wide enough for the preview to sit beside the table.
  beforeEach(() => stubViewportWidth(1440));
  afterEach(() => vi.unstubAllGlobals());

  it('lists the queries with their runs, average time and last run', async () => {
    serveQueries([dailyOrders, revenueJoin]);
    renderPage();

    await screen.findByRole('link', { name: 'Daily orders' });
    expect(screen.getByRole('heading', { level: 1, name: 'Queries' })).toBeInTheDocument();
    const headers = screen.getAllByRole('columnheader').map(x => x.textContent);
    expect(headers).toEqual(['Name', 'Source', 'Runs', 'Average time', 'Last run', 'Subscriptions', 'Folder']);

    const daily = rowFor('Daily orders');
    expect(
      within(daily).getByRole('img', { name: 'Last 12 runs: 10 succeeded, 1 skipped, 1 failed. Newest run failed.' }),
    ).toBeInTheDocument();
    expect(within(daily).getByText('Orders per region, yesterday')).toBeInTheDocument();
    expect(within(daily).getByText('Warehouse')).toBeInTheDocument();
    expect(within(daily).getByText('38 ms')).toBeInTheDocument();
    const lastRun = within(daily).getByText(formatRelativeTime(fiveMinutesAgo));
    expect(lastRun).toHaveAttribute('title', formatDateTime(fiveMinutesAgo));
    expect(within(daily).getByText('3')).toBeInTheDocument();
    expect(within(daily).getByText('Finance/Daily')).toBeInTheDocument();

    const revenue = rowFor('Revenue join');
    expect(within(revenue).getByText('No runs yet')).toBeInTheDocument();
    expect(within(revenue).getByText('Never')).toBeInTheDocument();
    expect(within(revenue).getByText('Revenue watcher')).toBeInTheDocument();
    expect(within(revenue).getByText('+1')).toBeInTheDocument();
    expect(within(revenue).getByTitle('Warehouse, CRM')).toBeInTheDocument();
    expect(within(revenue).getByText('No folder')).toBeInTheDocument();
  });

  it('links each name to the query page and keeps the move action', async () => {
    serveQueries([dailyOrders]);
    renderPage();

    expect(await screen.findByRole('link', { name: 'Daily orders' })).toHaveAttribute('href', '/queries/1');
    expect(screen.getByRole('button', { name: 'Move Daily orders to a folder' })).toBeInTheDocument();
  });

  it('offers sorting only on the columns the server sorts by', async () => {
    serveQueries([dailyOrders]);
    renderPage();

    await screen.findByRole('link', { name: 'Daily orders' });
    const table = screen.getByRole('table', { name: 'Saved queries' });
    const sortButtons = within(table)
      .getAllByRole('button')
      .filter(x => x.closest('[role="columnheader"]'))
      .map(x => x.textContent);
    expect(sortButtons).toEqual(['Name', 'Subscriptions']);
  });

  it('opens the preview on a row click, keeps it in the URL and closes it with Escape', async () => {
    serveQueries([dailyOrders, revenueJoin]);
    renderPage();

    await screen.findByRole('link', { name: 'Daily orders' });
    fireEvent.click(within(rowFor('Revenue join')).getByText('Never'));

    const peek = await screen.findByRole('complementary', { name: 'Query preview' });
    expect(location()).toBe('/queries?peek=2');
    expect(within(peek).getByRole('heading', { name: 'Revenue join' })).toBeInTheDocument();
    expect(within(peek).getByText('SELECT account_id, SUM(amount) FROM payments GROUP BY account_id')).toBeInTheDocument();
    expect(within(peek).getByText('SELECT id, name FROM dbo.accounts')).toBeInTheDocument();
    expect(within(peek).getByText(', SQL Server')).toBeInTheDocument();
    expect(within(peek).getByRole('link', { name: 'Open query' })).toHaveAttribute('href', '/queries/2');
    // The preview shows the columns the table drops while it is open.
    expect(screen.queryByRole('columnheader', { name: 'Folder' })).not.toBeInTheDocument();
    expect(rowFor('Revenue join')).toHaveClass('bg-brand-50');

    fireEvent.keyDown(document.activeElement ?? document.body, { key: 'Escape' });

    await waitFor(() => expect(screen.queryByRole('complementary', { name: 'Query preview' })).not.toBeInTheDocument());
    expect(location()).toBe('/queries');
    expect(rowFor('Revenue join')).toHaveFocus();
  });

  it('opens the preview with Enter on a row and gives focus back to it from the close button', async () => {
    serveQueries([dailyOrders]);
    renderPage();

    await screen.findByRole('link', { name: 'Daily orders' });
    const row = rowFor('Daily orders');
    row.focus();
    fireEvent.keyDown(row, { key: 'Enter' });

    const peek = await screen.findByRole('complementary', { name: 'Query preview' });
    expect(peek).toHaveFocus();
    expect(within(peek).getByText('Last 12 runs: 10 succeeded, 1 skipped, 1 failed. Newest run failed.')).toBeInTheDocument();
    expect(within(peek).getByText('SELECT region, COUNT(*) FROM orders GROUP BY region')).toBeInTheDocument();

    fireEvent.click(within(peek).getByRole('button', { name: 'Close preview' }));

    await waitFor(() => expect(screen.queryByRole('complementary', { name: 'Query preview' })).not.toBeInTheDocument());
    expect(rowFor('Daily orders')).toHaveFocus();
  });

  it('closes the preview on Back', async () => {
    serveQueries([dailyOrders, revenueJoin]);
    renderPage();

    await screen.findByRole('link', { name: 'Daily orders' });
    fireEvent.click(within(rowFor('Daily orders')).getByText('38 ms'));
    await screen.findByRole('complementary', { name: 'Query preview' });
    // Moving to another query replaces the entry, so one Back closes the preview.
    fireEvent.click(within(rowFor('Revenue join')).getByText('Never'));
    await waitFor(() => expect(location()).toBe('/queries?peek=2'));

    fireEvent.click(screen.getByRole('button', { name: 'Browser back' }));

    await waitFor(() => expect(screen.queryByRole('complementary', { name: 'Query preview' })).not.toBeInTheDocument());
    expect(location()).toBe('/queries');
  });

  it('keeps Enter on the name link for the link', async () => {
    serveQueries([dailyOrders]);
    renderPage();

    const link = await screen.findByRole('link', { name: 'Daily orders' });
    fireEvent.keyDown(link, { key: 'Enter' });

    expect(screen.queryByRole('complementary', { name: 'Query preview' })).not.toBeInTheDocument();
    expect(location()).toBe('/queries');
  });

  it('restores the preview from the URL', async () => {
    serveQueries([dailyOrders, revenueJoin]);
    renderPage('/queries?peek=1');

    const peek = await screen.findByRole('complementary', { name: 'Query preview' });
    expect(await within(peek).findByRole('heading', { name: 'Daily orders' })).toBeInTheDocument();
    expect(within(peek).getByText('Finance/Daily')).toBeInTheDocument();
  });

  it('opens the query page on a double click', async () => {
    serveQueries([dailyOrders]);
    renderPage();

    await screen.findByRole('link', { name: 'Daily orders' });
    fireEvent.doubleClick(within(rowFor('Daily orders')).getByText('38 ms'));

    expect(location()).toBe('/queries/1');
  });

  it('says when there are no queries and offers to create one', async () => {
    serveQueries([]);
    renderPage();

    expect(await screen.findByText('No saved queries yet')).toBeInTheDocument();
    // The empty state sits in the table's frame, beside the table: a table holds rows only.
    const table = screen.getByRole('table', { name: 'Saved queries' });
    expect(table).not.toContainElement(screen.getByText('No saved queries yet'));
    const frame = table.parentElement!;
    expect(within(frame).getByRole('button', { name: 'New query' }).closest('a')).toHaveAttribute('href', '/queries/new');
  });

  it('says when nothing matches the filters and clears them', async () => {
    const requests = serveQueries([dailyOrders]);
    renderPage('/queries?searchTerm=nothing');

    expect(await screen.findByText('No queries match these filters')).toBeInTheDocument();
    expect(screen.getByRole('searchbox', { name: 'Search queries by name' })).toHaveValue('nothing');
    expect(requests.at(-1)?.searchParams.get('searchTerm')).toBe('nothing');

    fireEvent.click(screen.getByRole('button', { name: 'Clear filters' }));

    expect(await screen.findByRole('link', { name: 'Daily orders' })).toBeInTheDocument();
    expect(location()).toBe('/queries');
    expect(screen.getByRole('searchbox', { name: 'Search queries by name' })).toHaveValue('');
  });
});
