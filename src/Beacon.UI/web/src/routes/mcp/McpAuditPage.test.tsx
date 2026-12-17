import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';
import { renderWithProviders } from '@/test/render';
import { permissionsHandler } from '@/test/permissions';
import { mswServer } from '../../../vitest.setup';
import McpAuditPage from './McpAuditPage';

vi.mock('sonner', () => ({
  toast: { success: vi.fn(), error: vi.fn() },
}));

/** The Auditor's MCP audit page: the tool calls of a window, newest first, paged, with the server's own fields. */

function row(overrides: Record<string, unknown>) {
  return {
    id: 1,
    createdTime: '2026-10-10T08:00:00Z',
    userId: 3,
    tool: 'query',
    parameters: null,
    dataSourceId: 1,
    projectId: 2,
    executionTimeMs: 125,
    resultRowCount: 40,
    errorMessage: null,
    callerKind: 'user',
    callerHash: 'abc123hash',
    traceId: null,
    spanId: null,
    mcpSessionId: null,
    upstreamRequestId: null,
    apiKeyId: null,
    contentHash: null,
    statements: [],
    ...overrides,
  };
}

function serveAudit(items: unknown[], requests: URL[] = []) {
  mswServer.use(
    permissionsHandler({ permissions: ['Auditor'] }),
    http.get('*/beacon/api/mcp/audit', ({ request }) => {
      requests.push(new URL(request.url));
      return HttpResponse.json({ items, totalCount: items.length, page: 1, pageSize: 50 });
    }),
  );
  return requests;
}

describe('McpAuditPage', () => {
  it('lists the calls the server returns with caller, project, duration and outcome', async () => {
    const requests = serveAudit([
      row({ id: 1 }),
      row({ id: 2, tool: 'ask', projectId: null, userId: null, callerKind: 'api_key', callerHash: 'zzz999', errorMessage: 'Statement timed out' }),
    ]);

    renderWithProviders(<McpAuditPage />);

    expect(await screen.findByText('query')).toBeInTheDocument();
    expect(screen.getByText('ask')).toBeInTheDocument();
    expect(screen.getByText('abc123hash')).toBeInTheDocument();
    expect(screen.getByText('api_key')).toBeInTheDocument();
    expect(screen.getByText('Success')).toBeInTheDocument();
    expect(screen.getByText('Statement timed out')).toBeInTheDocument();
    expect(screen.getAllByText('125 ms')).toHaveLength(2);
    expect(requests[0].searchParams.get('page')).toBe('1');
    expect(requests[0].searchParams.get('from')).not.toBeNull();
  });

  it('names the project and the user, and shows the time to the second', async () => {
    serveAudit([
      row({ id: 1, createdTime: '2026-10-10T08:00:41Z', projectName: 'Lending', userLabel: 'Ana Horvat' }),
      row({ id: 2, tool: 'ask', projectName: null, userLabel: null }),
    ]);

    renderWithProviders(<McpAuditPage />);

    expect(await screen.findByText('Lending')).toBeInTheDocument();
    expect(screen.getByText('Ana Horvat')).toBeInTheDocument();
    expect(screen.getByText('#2')).toBeInTheDocument();
    expect(screen.getByText('#3')).toBeInTheDocument();
    expect(screen.getByText(/:00:41/)).toBeInTheDocument();
  });

  it('opens a call with its identifiers, parameters and statements', async () => {
    serveAudit([
      row({
        id: 7,
        tool: 'ask',
        parameters: '{"question":"overdue loans"}',
        mcpSessionId: 'session-1',
        traceId: 'trace-1',
        upstreamRequestId: 'upstream-1',
        statements: [
          { id: 1, purpose: 'initial', dataSourceId: 4, rowCount: null, durationMs: 120, errorClass: 'SqlError', sqlHash: 'hash-1', sql: null },
          { id: 2, purpose: 'repair', dataSourceId: 4, rowCount: 3, durationMs: 80, errorClass: null, sqlHash: 'hash-2', sql: 'SELECT 1' },
        ],
      }),
    ]);

    renderWithProviders(<McpAuditPage />);
    fireEvent.click(await screen.findByText('ask'));

    const dialog = await screen.findByRole('dialog', { name: /^Tool call/ });
    expect(within(dialog).getByText('session-1')).toBeInTheDocument();
    expect(within(dialog).getByText('trace-1')).toBeInTheDocument();
    expect(within(dialog).getByText('upstream-1')).toBeInTheDocument();
    expect(within(dialog).getByText(/"question": "overdue loans"/)).toBeInTheDocument();
    expect(within(dialog).getByText('Statements (2)')).toBeInTheDocument();
    expect(within(dialog).getByText('SqlError')).toBeInTheDocument();
    expect(within(dialog).getByText('SELECT 1')).toBeInTheDocument();
    expect(within(dialog).getByText('hash-1')).toBeInTheDocument();
  });

  it('says when a call has no stored parameters and ran no statement', async () => {
    serveAudit([row({ id: 1 })]);

    renderWithProviders(<McpAuditPage />);
    fireEvent.click(await screen.findByText('query'));

    const dialog = await screen.findByRole('dialog', { name: /^Tool call/ });
    expect(within(dialog).getByText(/Not stored/)).toBeInTheDocument();
    expect(within(dialog).getByText('This call ran no statement on a data source.')).toBeInTheDocument();
  });

  it('names a system caller and shows the client, HTTP status and response size of a call', async () => {
    serveAudit([
      row({
        id: 1, tool: 'api_orders', userId: null, callerKind: 'System', callerName: 'aiproxy',
        clientName: 'Claude Code', clientVersion: '2.1.0', httpStatusCode: 404, responseBytes: 1532,
      }),
    ]);

    renderWithProviders(<McpAuditPage />);
    expect(await screen.findByText('aiproxy')).toBeInTheDocument();
    fireEvent.click(screen.getByText('api_orders'));

    const dialog = await screen.findByRole('dialog', { name: /^Tool call/ });
    expect(within(dialog).getByText('aiproxy (System)')).toBeInTheDocument();
    expect(within(dialog).getByText('Claude Code 2.1.0')).toBeInTheDocument();
    expect(within(dialog).getByText('404')).toBeInTheDocument();
    expect(within(dialog).getByText(/bytes$/)).toBeInTheDocument();
  });

  it('says so when nothing was recorded', async () => {
    serveAudit([]);

    renderWithProviders(<McpAuditPage />);

    expect(await screen.findByText('No tool calls')).toBeInTheDocument();
  });

  it('reads nothing for a user without the Auditor permission', async () => {
    let reads = 0;
    mswServer.use(
      permissionsHandler({ permissions: ['SecurityAdmin'] }),
      http.get('*/beacon/api/mcp/audit', () => {
        reads++;
        return HttpResponse.json({ items: [], totalCount: 0, page: 1, pageSize: 50 });
      }),
    );

    renderWithProviders(<McpAuditPage />);

    await waitFor(() => expect(screen.queryByText('Loading…')).toBeNull());
    expect(reads).toBe(0);
  });
});
