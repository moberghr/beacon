import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';
import { toast } from 'sonner';
import { renderWithProviders } from '@/test/render';
import { permissionsHandler } from '@/test/permissions';
import { mswServer } from '../../../vitest.setup';
import ExecutionLogPage from './ExecutionLogPage';

vi.mock('sonner', () => ({
  toast: { success: vi.fn(), error: vi.fn(), warning: vi.fn() },
}));

function entry(overrides: Record<string, unknown>) {
  return {
    id: 1,
    createdTime: '2026-12-10T08:00:00Z',
    completedTime: '2026-12-10T08:00:01Z',
    status: 2,
    success: true,
    executionContext: 'QueryStepPreview',
    dataSourceId: 3,
    dataSourceName: 'Warehouse',
    triggeredByUserId: 7,
    resultCount: 40,
    executionTimeMs: 125,
    queryText: "SELECT * FROM orders WHERE status = '?'",
    errorMessage: null,
    ...overrides,
  };
}

function serve(items: unknown[], permissions: Parameters<typeof permissionsHandler>[0] = { permissions: ['Auditor'] }) {
  const requests: URL[] = [];
  mswServer.use(
    permissionsHandler(permissions),
    http.get('*/beacon/api/execution-log', ({ request }) => {
      requests.push(new URL(request.url));
      return HttpResponse.json({ items, totalCount: items.length, pageCount: items.length === 0 ? 0 : 1 });
    }),
  );
  return requests;
}

describe('ExecutionLogPage', () => {
  it('lists the statements of the last seven whole UTC days, newest first, and reads once', async () => {
    const requests = serve([entry({ id: 1 }), entry({ id: 2, status: 3, success: false, executionContext: 'SubscriptionStep', errorMessage: 'Statement timed out' })]);

    renderWithProviders(<ExecutionLogPage />);

    const table = within(await screen.findByRole('table', { name: 'Executed statements' }));
    expect(await table.findByText('Failed')).toBeInTheDocument();
    expect(table.getByText('Query preview')).toBeInTheDocument();
    expect(table.getByText('Subscription run')).toBeInTheDocument();
    expect(table.getByText('Failed')).toBeInTheDocument();
    expect(table.getAllByText('Warehouse')).toHaveLength(2);

    expect(requests).toHaveLength(1);
    const params = requests[0].searchParams;
    expect(params.get('from')).toMatch(/T00:00:00\.000Z$/);
    expect(params.get('to')).toMatch(/T23:59:59\.999Z$/);
    expect(new Date(params.get('to') as string).getTime() - new Date(params.get('from') as string).getTime()).toBeLessThan(7 * 24 * 60 * 60 * 1000);
    expect(params.get('sort')).toBe('-createdTime');
    expect(params.get('pageSize')).toBe('20');
  });

  it('sends the chosen status and context as filters', async () => {
    const requests = serve([entry({})]);

    renderWithProviders(<ExecutionLogPage />);
    await screen.findByText('Warehouse');
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: '3' } });
    fireEvent.change(screen.getByLabelText('Ran by'), { target: { value: 'DataQualityRule' } });

    await waitFor(() => expect(requests.at(-1)?.searchParams.get('executionContext')).toBe('DataQualityRule'));
    expect(requests.at(-1)?.searchParams.get('status')).toBe('3');
  });

  it('shows a statement with its masked SQL and its error', async () => {
    serve([entry({ id: 9, status: 3, success: false, errorMessage: 'Statement timed out' })]);

    renderWithProviders(<ExecutionLogPage />);
    fireEvent.click(await screen.findByRole('button', { name: 'Details of statement 9' }));

    const dialog = within(await screen.findByRole('dialog'));
    expect(dialog.getByText("SELECT * FROM orders WHERE status = '?'")).toBeInTheDocument();
    expect(dialog.getByText('Statement timed out')).toBeInTheDocument();
    expect(dialog.getByText('User 7')).toBeInTheDocument();
  });

  it('tells a SecurityAdmin without the Auditor permission that only readable data sources are shown', async () => {
    serve([], { permissions: ['SecurityAdmin'] });

    renderWithProviders(<ExecutionLogPage />);

    expect(await screen.findByText(/Without the Auditor permission the log shows only those data sources/)).toBeInTheDocument();
  });

  it('exports the filtered window as the server CSV after a confirmation', async () => {
    serve([entry({})]);
    const exports: URL[] = [];
    mswServer.use(
      http.get('*/beacon/api/execution-log/export', ({ request }) => {
        exports.push(new URL(request.url));
        return new HttpResponse('id,status\n1,Succeeded\n', { headers: { 'Content-Type': 'text/csv', 'X-Beacon-Rows': '1', 'X-Beacon-Truncated': 'false' } });
      }),
    );
    URL.createObjectURL = vi.fn(() => 'blob:log');
    URL.revokeObjectURL = vi.fn();

    renderWithProviders(<ExecutionLogPage />);
    await screen.findByText('Warehouse');
    fireEvent.click(screen.getByRole('button', { name: 'Export CSV' }));
    expect(exports).toEqual([]);
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Download' }));

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('Exported 1 row.'));
    expect(exports).toHaveLength(1);
    expect(exports[0].searchParams.get('from')).toMatch(/T00:00:00\.000Z$/);
  });
});
