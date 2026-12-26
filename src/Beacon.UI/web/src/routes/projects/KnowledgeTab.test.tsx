import { beforeEach, describe, expect, it, vi } from 'vitest';
import { http, HttpResponse } from 'msw';
import { Route, Routes } from 'react-router-dom';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { toast } from 'sonner';
import { mswServer } from '../../../vitest.setup';
import { renderWithProviders } from '@/test/render';
import { permissionsHandler } from '@/test/permissions';
import { ProjectMembershipManagement, ProjectRole } from '@/lib/enums';
import ProjectDetailPage from './ProjectDetailPage';
import { KnowledgeTab, SYNC_ALREADY_RUNNING, SYNC_PROGRESS_UNKNOWN } from './KnowledgeTab';
import { ImportedDocumentsSection } from './ImportedDocumentsSection';

vi.mock('sonner', () => ({
  toast: { success: vi.fn(), error: vi.fn(), warning: vi.fn() },
}));

const LIST = '*/beacon/api/projects/5/knowledge-sources';
const PAIRS = '*/beacon/api/projects/5/question-answers';

function source(overrides: Record<string, unknown> = {}) {
  return {
    id: 31,
    type: 1,
    name: 'Engineering wiki',
    baseUrl: 'https://example.atlassian.net',
    spaceKeys: ['ENG', 'OPS'],
    labelFilter: [],
    rootPageId: null,
    lastSyncedTime: null,
    lastFullPassTime: null,
    disabledTime: null,
    audience: 0,
    createdTime: '2026-11-30T10:00:00Z',
    documentCount: 12,
    lastSyncTaskId: null,
    lastSyncState: null,
    lastSyncRequestedTime: null,
    lastSyncStartedTime: null,
    lastSyncFinishedTime: null,
    lastSyncFailureCode: null,
    lastSyncWarningCount: null,
    ...overrides,
  };
}

function page(items: unknown[]) {
  return {
    items,
    totalCount: items.length,
    pageCount: items.length === 0 ? 0 : 1,
  };
}

function task(state: number, overrides: Record<string, unknown> = {}) {
  return {
    taskId: 77,
    jobId: 'job-9',
    state,
    createdTime: '2026-12-02T09:00:00Z',
    startedTime: null,
    finishedTime: null,
    failureCode: null,
    warningCount: null,
    ...overrides,
  };
}

const syncStarted = http.post('*/beacon/api/knowledge-sources/31/syncs', () =>
  HttpResponse.json({ taskId: 77, jobId: 'job-9', state: 0 }, { status: 202 }),
);

function renderTab(canManage: boolean) {
  return renderWithProviders(<KnowledgeTab projectId={5} canManage={canManage} />);
}

beforeEach(() => {
  vi.mocked(toast.success).mockClear();
  vi.mocked(toast.error).mockClear();
  vi.mocked(toast.warning).mockClear();
});

describe('ProjectDetailPage Knowledge tab', () => {
  function project(myRole: ProjectRole) {
    return {
      project: {
        id: 5,
        name: 'Ledger',
        description: null,
        totalTables: 0,
        qualityScore: null,
        codeReferenceCount: 0,
        lastScanAt: null,
        dataSources: [],
        repositories: [],
        hasDocumentation: false,
        requiresMembership: false,
        myRole,
        canManageMembers: false,
        openlyReachableDataSourceIds: [],
        sharedSourceProjects: [],
        sharedSourceGuardrails: [],
        membershipManagement: ProjectMembershipManagement.Beacon,
      },
    };
  }

  function renderPage() {
    return renderWithProviders(
      <Routes>
        <Route path="/projects/:id" element={<ProjectDetailPage />} />
      </Routes>,
      { initialEntries: ['/projects/5'] },
    );
  }

  it('shows no Knowledge tab while the deployment imports no knowledge sources', async () => {
    mswServer.use(
      permissionsHandler({ isAdmin: true, knowledgeSourcesEnabled: false }),
      http.get('*/beacon/api/projects/5', () => HttpResponse.json(project(ProjectRole.ProjectAdmin))),
    );

    renderPage();

    expect(await screen.findByRole('tab', { name: /documentation/i })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: /knowledge/i })).not.toBeInTheDocument();
  });

  it('shows the tab while only push sources are on, and offers only those', async () => {
    mswServer.use(
      permissionsHandler({ isAdmin: true, knowledgeSourcesEnabled: false, pushSourcesEnabled: true }),
      http.get('*/beacon/api/projects/5', () => HttpResponse.json(project(ProjectRole.ProjectAdmin))),
      http.get(LIST, () => HttpResponse.json(page([]))),
    );

    renderPage();
    fireEvent.click(await screen.findByRole('tab', { name: /knowledge/i }));

    expect(await screen.findByRole('button', { name: 'Add push source' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add knowledge source' })).not.toBeInTheDocument();
  });

  it('shows the tab while only questions and answers are on, and lets a project admin without DataSourceAdmin write them', async () => {
    mswServer.use(
      permissionsHandler({ knowledgeSourcesEnabled: false, questionAnswersEnabled: true }),
      http.get('*/beacon/api/projects/5', () => HttpResponse.json(project(ProjectRole.ProjectAdmin))),
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.get(PAIRS, () => HttpResponse.json(page([]))),
    );

    renderPage();
    fireEvent.click(await screen.findByRole('tab', { name: /knowledge/i }));

    expect(await screen.findByRole('button', { name: 'Add question' })).toBeInTheDocument();
    expect(await screen.findByText('No questions and answers yet')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add knowledge source' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add push source' })).not.toBeInTheDocument();
  });

  it('shows the tab to a reader, without the actions that change a source', async () => {
    mswServer.use(
      permissionsHandler({ knowledgeSourcesEnabled: true }),
      http.get('*/beacon/api/projects/5', () => HttpResponse.json(project(ProjectRole.Viewer))),
      http.get(LIST, () => HttpResponse.json(page([source()]))),
    );

    renderPage();
    fireEvent.click(await screen.findByRole('tab', { name: /knowledge/i }));

    expect(await screen.findByText('Engineering wiki')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /add knowledge source/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /sync engineering wiki now/i })).not.toBeInTheDocument();
    expect(screen.getByText(/Only a DataSourceAdmin who is a project admin/)).toBeInTheDocument();
  });

  it('offers the actions to a DataSourceAdmin who is a project admin of the project only', async () => {
    mswServer.use(
      permissionsHandler({
        knowledgeSourcesEnabled: true,
        permissions: ['DataSourceAdmin'],
      }),
      http.get('*/beacon/api/projects/5', () => HttpResponse.json(project(ProjectRole.Editor))),
      http.get(LIST, () => HttpResponse.json(page([source()]))),
    );

    const view = renderPage();
    fireEvent.click(await screen.findByRole('tab', { name: /knowledge/i }));
    expect(await screen.findByText('Engineering wiki')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /add knowledge source/i })).not.toBeInTheDocument();
    view.unmount();

    mswServer.use(http.get('*/beacon/api/projects/5', () => HttpResponse.json(project(ProjectRole.ProjectAdmin))));
    renderPage();
    fireEvent.click(await screen.findByRole('tab', { name: /knowledge/i }));
    expect(await screen.findByRole('button', { name: /add knowledge source/i })).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: /sync engineering wiki now/i })).toBeEnabled();
  });
});

describe('push sources', () => {
  const push = (overrides: Record<string, unknown> = {}) =>
    source({
      id: 40,
      type: 2,
      name: 'CRM handbook',
      baseUrl: null,
      spaceKeys: [],
      pushKey: 'crm-handbook',
      apiKeyIds: [7, 9],
      ...overrides,
    });

  function renderPush(confluenceEnabled = false, pushEnabled = true) {
    return renderWithProviders(
      <KnowledgeTab projectId={5} canManage confluenceEnabled={confluenceEnabled} pushEnabled={pushEnabled} />,
    );
  }

  it('lists a push source with its key and API key ids, and offers no test or sync', async () => {
    mswServer.use(http.get(LIST, () => HttpResponse.json(page([push(), push({ id: 41, name: 'Empty', apiKeyIds: [] })]))));

    renderPush();

    expect(await screen.findByText('CRM handbook')).toBeInTheDocument();
    expect(screen.getAllByText('crm-handbook').length).toBeGreaterThan(0);
    expect(screen.getByText('7, 9')).toBeInTheDocument();
    expect(screen.getByText('No API key')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /sync crm handbook now/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /test connection/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add knowledge source' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Disable CRM handbook' })).toBeEnabled();
  });

  it('offers no actions on a source whose type is turned off', async () => {
    mswServer.use(http.get(LIST, () => HttpResponse.json(page([source(), push()]))));

    renderPush(true, false);

    expect(await screen.findByText('Turned off on this server')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit CRM handbook' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Edit Engineering wiki' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add push source' })).not.toBeInTheDocument();
  });

  it('adds a push source with its key and API key ids, after checking them', async () => {
    let sent: unknown = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.post('*/beacon/api/projects/5/push-sources', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ knowledgeSourceId: 40 });
      }),
    );

    renderPush();
    fireEvent.click(await screen.findByRole('button', { name: 'Add push source' }));
    fireEvent.change(screen.getByLabelText(/^Name/), { target: { value: ' CRM handbook ' } });
    fireEvent.change(screen.getByLabelText(/^Key/), { target: { value: 'CRM Handbook' } });
    fireEvent.change(screen.getByLabelText(/^API key ids/), { target: { value: 'crm' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add source' }));

    expect(await screen.findByText(/Use lower-case letters/)).toBeInTheDocument();
    expect(screen.getByText(/Enter the ids of the API keys as numbers/)).toBeInTheDocument();
    expect(sent).toBeNull();

    fireEvent.change(screen.getByLabelText(/^Key/), { target: { value: 'crm-handbook' } });
    fireEvent.change(screen.getByLabelText(/^API key ids/), { target: { value: '7, 9 7' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add source' }));

    await waitFor(() => expect(sent).toEqual({ name: 'CRM handbook', key: 'crm-handbook', apiKeyIds: [7, 9] }));
  });

  it('accepts every API key id the server accepts, and none above them', async () => {
    let sent: unknown = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.post('*/beacon/api/projects/5/push-sources', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ knowledgeSourceId: 40 });
      }),
    );

    renderPush();
    fireEvent.click(await screen.findByRole('button', { name: 'Add push source' }));
    fireEvent.change(screen.getByLabelText(/^Name/), { target: { value: 'CRM handbook' } });
    fireEvent.change(screen.getByLabelText(/^Key/), { target: { value: 'crm-handbook' } });

    for (const refused of ['2147483648', '9999999999', '10000000000', '0', '07', '-1', '1.5', '1e3']) {
      fireEvent.change(screen.getByLabelText(/^API key ids/), { target: { value: `7, ${refused}` } });
      fireEvent.click(screen.getByRole('button', { name: 'Add source' }));
      expect(await screen.findByText(/Enter the ids of the API keys as numbers/)).toBeInTheDocument();
      expect(sent).toBeNull();
    }

    fireEvent.change(screen.getByLabelText(/^API key ids/), { target: { value: '1000000000, 2147483647' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add source' }));

    await waitFor(() =>
      expect(sent).toEqual({ name: 'CRM handbook', key: 'crm-handbook', apiKeyIds: [1000000000, 2147483647] }),
    );
  });

  it('sends the whole key list on an edit, keeps the key, and shows a refusal in the form', async () => {
    let sent: unknown = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([push()]))),
      http.put('*/beacon/api/push-sources/40', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ title: 'Every API key must be active.' }, { status: 400 });
      }),
    );

    renderPush();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit CRM handbook' }));
    expect(screen.getByLabelText(/^Key/)).toBeDisabled();
    fireEvent.change(screen.getByLabelText(/^API key ids/), { target: { value: '9' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(sent).toEqual({ name: 'CRM handbook', apiKeyIds: [9] }));
    expect(await screen.findByText('The push source was not saved')).toBeInTheDocument();
    expect(screen.getByText('Every API key must be active.')).toBeInTheDocument();
  });
});

describe('questions and answers', () => {
  const pair = (overrides: Record<string, unknown> = {}) => ({
    id: 70,
    question: 'What is an arrear?',
    answer: 'A payment more than 30 days late.',
    link: 'https://wiki.example.com/arrears',
    updatedTime: '2026-12-01T08:00:00Z',
    ...overrides,
  });

  function renderPairs(canCurate = true, canManage = false) {
    return renderWithProviders(
      <KnowledgeTab
        projectId={5}
        canManage={canManage}
        confluenceEnabled={false}
        questionAnswersEnabled
        canCurate={canCurate}
      />,
    );
  }

  it('lists the pairs with their link, and offers a reader no changes', async () => {
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.get(PAIRS, () => HttpResponse.json(page([pair()]))),
    );

    renderPairs(false);

    const table = await screen.findByRole('table', { name: 'Questions and answers' });
    expect(await within(table).findByText('What is an arrear?')).toBeInTheDocument();
    expect(within(table).getByText('A payment more than 30 days late.')).toBeInTheDocument();
    expect(within(table).getByRole('link', { name: 'Link of What is an arrear?' })).toHaveAttribute(
      'href',
      'https://wiki.example.com/arrears',
    );
    expect(screen.queryByRole('button', { name: 'Add question' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Edit / })).not.toBeInTheDocument();
    expect(screen.getByText(/Only a project admin of this project/)).toBeInTheDocument();
  });

  it('lets a reader expand an answer that is cut off, and offers nothing on one that fits', async () => {
    // jsdom lays nothing out: the long answer is given a taller content than its box.
    const long = 'First line.\nSecond line.\nThird line.\nFourth line.';
    const height = vi
      .spyOn(Element.prototype, 'scrollHeight', 'get')
      .mockImplementation(function (this: Element) {
        return this.textContent === long ? 80 : 0;
      });
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.get(PAIRS, () => HttpResponse.json(page([pair({ answer: long }), pair({ id: 71, question: 'Short?' })]))),
    );

    renderPairs(false);

    const expand = await screen.findByRole('button', { name: 'Show full answer: What is an arrear?' });
    expect(screen.queryByRole('button', { name: 'Show full answer: Short?' })).not.toBeInTheDocument();
    const answer = screen.getByText(/Fourth line/);
    expect(answer).toHaveClass('line-clamp-3');
    expect(expand).toHaveAttribute('aria-expanded', 'false');

    fireEvent.click(expand);
    expect(answer).not.toHaveClass('line-clamp-3');
    fireEvent.click(screen.getByRole('button', { name: 'Show less: What is an arrear?' }));
    expect(answer).toHaveClass('line-clamp-3');
    height.mockRestore();
  });

  it('adds a pair after checking it, trimmed and without an empty link', async () => {
    let sent: unknown = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.get(PAIRS, () => HttpResponse.json(page([]))),
      http.post(PAIRS, async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ documentId: 70, reindexFailed: false, indexingPending: false });
      }),
    );

    renderPairs();
    fireEvent.click(await screen.findByRole('button', { name: 'Add question' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(/^Link/), { target: { value: 'http://example.com' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add question' }));

    expect(await within(dialog).findByText('Enter the question.')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter the answer.')).toBeInTheDocument();
    expect(within(dialog).getByText(/Enter a full https address/)).toBeInTheDocument();
    expect(sent).toBeNull();

    fireEvent.change(within(dialog).getByLabelText(/^Question/), { target: { value: ' What is an arrear? ' } });
    fireEvent.change(within(dialog).getByLabelText(/^Answer/), { target: { value: 'A late payment.' } });
    fireEvent.change(within(dialog).getByLabelText(/^Link/), { target: { value: ' ' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add question' }));

    await waitFor(() => expect(sent).toEqual({ question: 'What is an arrear?', answer: 'A late payment.', link: null }));
  });

  it('edits a pair from its stored values and shows a refusal in the form', async () => {
    let sent: unknown = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.get(PAIRS, () => HttpResponse.json(page([pair()]))),
      http.put(`${PAIRS}/70`, async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ title: 'The answer is too long.' }, { status: 400 });
      }),
    );

    renderPairs();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit What is an arrear?' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByLabelText(/^Question/)).toHaveValue('What is an arrear?');
    fireEvent.change(within(dialog).getByLabelText(/^Answer/), { target: { value: 'New answer.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() =>
      expect(sent).toEqual({
        question: 'What is an arrear?',
        answer: 'New answer.',
        link: 'https://wiki.example.com/arrears',
      }),
    );
    expect(await screen.findByText('The answer is too long.')).toBeInTheDocument();
  });

  it('saves a pair whose link has the scheme in upper case, as the server accepts it', async () => {
    const link = 'HTTPS://wiki.example.com/arrears';
    let sent: unknown = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.get(PAIRS, () => HttpResponse.json(page([pair({ link })]))),
      http.put(`${PAIRS}/70`, async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ documentId: 70, reindexFailed: false, indexingPending: false });
      }),
    );

    renderPairs();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit What is an arrear?' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(/^Answer/), { target: { value: 'New answer.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(sent).toEqual({ question: 'What is an arrear?', answer: 'New answer.', link }));
  });

  it('deletes a pair only after it is confirmed', async () => {
    let deleted = 0;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.get(PAIRS, () => HttpResponse.json(page(deleted === 0 ? [pair()] : []))),
      http.delete(`${PAIRS}/70`, () => {
        deleted += 1;
        return new HttpResponse(null, { status: 204 });
      }),
    );

    renderPairs();
    fireEvent.click(await screen.findByRole('button', { name: 'Delete What is an arrear?' }));
    expect(deleted).toBe(0);
    fireEvent.click(await screen.findByRole('button', { name: 'Delete' }));

    await waitFor(() => expect(deleted).toBe(1));
    expect(await screen.findByText('No questions and answers yet')).toBeInTheDocument();
  });

  it('sends the search to the server', async () => {
    let searched: string | null = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.get(PAIRS, ({ request }) => {
        searched = new URL(request.url).searchParams.get('search');
        return HttpResponse.json(page([]));
      }),
    );

    renderPairs(false);
    fireEvent.change(await screen.findByLabelText('Search questions and answers'), { target: { value: 'arrear' } });

    await waitFor(() => expect(searched).toBe('arrear'));
    expect(await screen.findByText('No question or answer matches')).toBeInTheDocument();
  });

  it('lets a DataSourceAdmin disable or remove the source of the pairs, but not edit, test or sync it', async () => {
    mswServer.use(
      http.get(PAIRS, () => HttpResponse.json(page([]))),
      http.get(LIST, () =>
        HttpResponse.json(
          page([source({ id: 50, type: 3, name: 'Questions and answers', baseUrl: null, spaceKeys: [], documentCount: 1 })]),
        ),
      ),
    );

    renderPairs(true, true);

    expect(await screen.findByRole('button', { name: 'Disable Questions and answers' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Remove Questions and answers' })).toBeEnabled();
    expect(screen.getByText('Written in Beacon')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit Questions and answers' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /sync|test connection/i })).not.toBeInTheDocument();
  });
});

describe('KnowledgeTab', () => {
  it("starts empty, with no rows but the server's", async () => {
    mswServer.use(http.get(LIST, () => HttpResponse.json(page([]))));

    renderTab(true);

    expect(await screen.findByText('No knowledge sources yet')).toBeInTheDocument();
    expect(screen.getByText('Add a Confluence site to import its pages into this project.')).toBeInTheDocument();
    expect(screen.queryByText('Engineering wiki')).not.toBeInTheDocument();
  });

  it('lists the sources the server returns, a page of 20, with their state', async () => {
    let requested = null as URL | null;
    mswServer.use(
      http.get(LIST, ({ request }) => {
        requested = new URL(request.url);
        return HttpResponse.json(
          page([
            source({
              labelFilter: ['runbook'],
              lastSyncedTime: new Date().toISOString(),
              rootPageId: '12345',
            }),
            source({
              id: 32,
              name: 'Old wiki',
              disabledTime: '2026-12-01T08:00:00Z',
              documentCount: 0,
            }),
          ]),
        );
      }),
    );

    renderTab(true);

    const table = await screen.findByRole('table', {
      name: 'Knowledge sources',
    });
    expect(await within(table).findByText('Engineering wiki')).toBeInTheDocument();
    expect(within(table).getAllByText('example.atlassian.net')).toHaveLength(2);
    expect(within(table).getAllByText('ENG, OPS')).toHaveLength(2);
    expect(within(table).getByText('runbook')).toBeInTheDocument();
    expect(within(table).getByText('Any')).toBeInTheDocument();
    expect(within(table).getByText('12345')).toBeInTheDocument();
    expect(within(table).getAllByText('Never synced')).toHaveLength(2);
    expect(within(table).queryByText('Last synced')).not.toBeInTheDocument();
    expect(within(table).getByText('Enabled')).toBeInTheDocument();
    expect(within(table).getByText('Disabled')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Enable Old wiki' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sync Old wiki now' })).toBeDisabled();
    expect(requested?.searchParams.get('pageSize')).toBe('20');
  });

  it('starts a sync, shows its progress, and reads the list again when it finishes', async () => {
    let reads = 0;
    let listReads = 0;
    mswServer.use(
      http.get(LIST, () => {
        listReads += 1;
        return HttpResponse.json(page([source()]));
      }),
      syncStarted,
      http.get('*/beacon/api/knowledge-sources/31/syncs/77', () => {
        reads += 1;
        return HttpResponse.json(reads === 1 ? task(1) : task(2, { warningCount: 0 }));
      }),
    );

    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: /sync engineering wiki now/i }));

    expect(
      await screen.findByRole('button', {
        name: /syncing… engineering wiki|sync queued… engineering wiki/i,
      }),
    ).toBeDisabled();
    const before = listReads;
    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('Engineering wiki synced'), { timeout: 5000 });
    await waitFor(() => expect(listReads).toBeGreaterThan(before));
    expect(await screen.findByRole('button', { name: /sync engineering wiki now/i })).toBeEnabled();
  });

  it('says when a sync is already running (429) and why a sync did not run', async () => {
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source()]))),
      http.post('*/beacon/api/knowledge-sources/31/syncs', () =>
        HttpResponse.json({ title: 'Too Many Requests', status: 429, detail: 'busy' }, { status: 429 }),
      ),
    );

    const view = renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: /sync engineering wiki now/i }));
    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(SYNC_ALREADY_RUNNING));
    view.unmount();

    mswServer.use(
      syncStarted,
      http.get('*/beacon/api/knowledge-sources/31/syncs/77', () =>
        HttpResponse.json(task(3, { failureCode: 'credentials_unreadable' })),
      ),
    );
    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: /sync engineering wiki now/i }));
    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('The stored credentials could not be read')),
    );
    expect(toast.success).not.toHaveBeenCalled();
  });

  it('tells an expired token apart when a sync fails with site_unauthorized', async () => {
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source()]))),
      syncStarted,
      http.get('*/beacon/api/knowledge-sources/31/syncs/77', () =>
        HttpResponse.json(task(3, { failureCode: 'site_unauthorized' })),
      ),
    );
    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: /sync engineering wiki now/i }));
    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('the token may have expired')),
    );
  });

  it.each([
    [1, 'Engineering wiki synced with 1 notice. Some pages were left out'],
    [3, 'Engineering wiki synced with 3 notices. Some pages were left out'],
  ])('says a success with %i warnings is not a clean sync', async (count, text) => {
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source()]))),
      syncStarted,
      http.get('*/beacon/api/knowledge-sources/31/syncs/77', () => HttpResponse.json(task(2, { warningCount: count }))),
    );
    renderTab(true);
    fireEvent.click(
      await screen.findByRole('button', {
        name: /sync engineering wiki now/i,
      }),
    );
    await waitFor(() => expect(toast.warning).toHaveBeenCalledWith(expect.stringContaining(text)));
    expect(toast.warning).toHaveBeenCalledWith(expect.stringContaining('Details are in the security audit.'));
    expect(toast.success).not.toHaveBeenCalled();
  });

  it('retries a failed status read and still ends in the success toast', async () => {
    let reads = 0;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source()]))),
      syncStarted,
      http.get('*/beacon/api/knowledge-sources/31/syncs/77', () => {
        reads += 1;
        return reads <= 2
          ? HttpResponse.json({ title: 'Server error', status: 500 }, { status: 500 })
          : HttpResponse.json(task(2, { warningCount: 0 }));
      }),
    );
    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: /sync engineering wiki now/i }));
    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('Engineering wiki synced'), { timeout: 8000 });
    expect(reads).toBe(3);
    expect(toast.error).not.toHaveBeenCalled();
  }, 12000);

  it('says the sync may still be running once three retries of the status read fail', async () => {
    let reads = 0;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source()]))),
      syncStarted,
      http.get('*/beacon/api/knowledge-sources/31/syncs/77', () => {
        reads += 1;
        return HttpResponse.json({ title: 'Server error', status: 500 }, { status: 500 });
      }),
    );
    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: /sync engineering wiki now/i }));
    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(SYNC_PROGRESS_UNKNOWN), { timeout: 8000 });
    expect(reads).toBe(4);
    expect(SYNC_PROGRESS_UNKNOWN).toContain('may still be running');
    expect(toast.success).not.toHaveBeenCalled();
  }, 12000);

  it("tests a saved source's connection from its row and says what the status means", async () => {
    let body: unknown = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source()]))),
      http.post('*/beacon/api/knowledge-sources/31/test', async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ success: false, status: 'unauthorized' });
      }),
    );

    renderTab(true);
    fireEvent.click(
      await screen.findByRole('button', {
        name: 'Test connection of Engineering wiki',
      }),
    );

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith(
        'Engineering wiki: The site refused the e-mail or API token. Check both, enter them again and save.',
      ),
    );
    expect(body).toEqual({});
  });

  it('checks the form before adding a source, and sends what was entered', async () => {
    let body: Record<string, unknown> | null = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.post(LIST, async ({ request }) => {
        body = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ knowledgeSourceId: 40 });
      }),
    );

    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: /add knowledge source/i }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByLabelText(/API token/)).toHaveAttribute('type', 'password');
    expect(within(dialog).queryByRole('button', { name: /test connection/i })).not.toBeInTheDocument();

    fireEvent.click(within(dialog).getByRole('button', { name: 'Add source' }));
    expect(await within(dialog).findByText('Enter a name.')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter at least one space key.')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter the e-mail of the Confluence account.')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter the API token of the Confluence account.')).toBeInTheDocument();

    fireEvent.change(within(dialog).getByLabelText(/^Name/), {
      target: { value: 'Engineering wiki' },
    });
    fireEvent.change(within(dialog).getByLabelText(/^Site URL/), {
      target: { value: 'http://example.atlassian.net' },
    });
    fireEvent.change(within(dialog).getByLabelText(/^Space keys/), {
      target: { value: 'ENG, OPS' },
    });
    fireEvent.change(within(dialog).getByLabelText(/^Labels/), {
      target: { value: 'runbook, how to' },
    });
    fireEvent.change(within(dialog).getByLabelText(/^Account e-mail/), {
      target: { value: 'bot@example.com' },
    });
    fireEvent.change(within(dialog).getByLabelText(/^API token/), {
      target: { value: 'tok-123' },
    });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add source' }));
    expect(
      await within(dialog).findByText(
        'Enter the site address starting with https://, for example https://example.atlassian.net.',
      ),
    ).toBeInTheDocument();
    expect(body).toBeNull();

    fireEvent.change(within(dialog).getByLabelText(/^Site URL/), {
      target: { value: 'https://example.atlassian.net' },
    });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add source' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(body).toEqual({
      name: 'Engineering wiki',
      baseUrl: 'https://example.atlassian.net',
      spaceKeys: ['ENG', 'OPS'],
      labelFilter: ['runbook', 'how to'],
      rootPageId: null,
      email: 'bot@example.com',
      apiToken: 'tok-123',
    });
  });

  it("shows the server's refusal in the form and keeps it open", async () => {
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.post(LIST, () =>
        HttpResponse.json(
          {
            title: 'Bad Request',
            status: 400,
            detail: 'Another knowledge source of this project already has this name.',
          },
          {
            status: 400,
            headers: { 'Content-Type': 'application/problem+json' },
          },
        ),
      ),
    );

    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: /add knowledge source/i }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(/^Name/), {
      target: { value: 'Engineering wiki' },
    });
    fireEvent.change(within(dialog).getByLabelText(/^Site URL/), {
      target: { value: 'https://example.atlassian.net' },
    });
    fireEvent.change(within(dialog).getByLabelText(/^Space keys/), {
      target: { value: 'ENG' },
    });
    fireEvent.change(within(dialog).getByLabelText(/^Account e-mail/), {
      target: { value: 'bot@example.com' },
    });
    fireEvent.change(within(dialog).getByLabelText(/^API token/), {
      target: { value: 'tok-123' },
    });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add source' }));

    expect(
      await within(dialog).findByText('Another knowledge source of this project already has this name.'),
    ).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('never prefills the credentials on an edit, keeps them when left empty, and tests the values in the form', async () => {
    let saved: Record<string, unknown> | null = null;
    let tested: Record<string, unknown> | null = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source({ labelFilter: ['runbook'] })]))),
      http.post('*/beacon/api/knowledge-sources/31/test', async ({ request }) => {
        tested = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ success: true, status: 'ok' });
      }),
      http.put('*/beacon/api/knowledge-sources/31', async ({ request }) => {
        saved = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ knowledgeSourceId: 31, changed: true });
      }),
    );

    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Engineering wiki' }));
    const dialog = await screen.findByRole('dialog');

    expect(within(dialog).getByLabelText(/^Name/)).toHaveValue('Engineering wiki');
    expect(within(dialog).getByLabelText(/^Space keys/)).toHaveValue('ENG, OPS');
    expect(within(dialog).getByLabelText(/^Account e-mail/)).toHaveValue('');
    expect(within(dialog).getByLabelText(/^API token/)).toHaveValue('');

    fireEvent.change(within(dialog).getByLabelText(/^Space keys/), {
      target: { value: 'ENG' },
    });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Test connection' }));
    expect(await within(dialog).findByText('Connected. Beacon signed in and can read the spaces.')).toBeInTheDocument();
    expect(tested).toEqual({
      baseUrl: 'https://example.atlassian.net',
      spaceKeys: ['ENG'],
      email: null,
      apiToken: null,
    });

    fireEvent.click(within(dialog).getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(saved).toEqual({
      name: 'Engineering wiki',
      baseUrl: 'https://example.atlassian.net',
      spaceKeys: ['ENG'],
      labelFilter: ['runbook'],
      rootPageId: null,
      email: null,
      apiToken: null,
    });
  });

  it('refuses to replace only one of the credentials', async () => {
    mswServer.use(http.get(LIST, () => HttpResponse.json(page([source()]))));

    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Engineering wiki' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(/^API token/), {
      target: { value: 'tok-456' },
    });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save changes' }));

    expect(await within(dialog).findByText(/Enter both the e-mail and the API token/)).toBeInTheDocument();
  });

  it('disables and enables a source', async () => {
    let body: unknown = null;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source()]))),
      http.put('*/beacon/api/knowledge-sources/31/enabled', async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({
          knowledgeSourceId: 31,
          disabledTime: '2026-12-02T10:00:00Z',
        });
      }),
    );

    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: 'Disable Engineering wiki' }));

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('Knowledge source disabled'));
    expect(body).toEqual({ enabled: false });
  });
});

describe('KnowledgeTab removal and last sync', () => {
  const finished = '2026-12-02T09:30:00Z';

  function audienceServer(audience: number) {
    const sent: unknown[] = [];
    const state = { audience };
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source({ audience: state.audience })]))),
      http.put('*/beacon/api/knowledge-sources/31/audience', async ({ request }) => {
        const body = (await request.json()) as { audience: number };
        sent.push(body);
        state.audience = body.audience;
        return HttpResponse.json({ knowledgeSourceId: 31, audience: body.audience });
      }),
    );
    return sent;
  }

  async function chooseAudience(audience: number) {
    fireEvent.click(await screen.findByRole('button', { name: 'Change audience of Engineering wiki' }));
    fireEvent.change(screen.getByLabelText(/^Audience/), { target: { value: String(audience) } });
  }

  it('makes a source public only after a confirmation that says who will be able to read it', async () => {
    const sent = audienceServer(0);
    renderTab(true);

    await chooseAudience(2);
    fireEvent.click(screen.getByRole('button', { name: 'Continue' }));

    const confirm = screen.getByRole('dialog', { name: 'Make these documents public?' });
    expect(confirm).toHaveTextContent(/Anyone will be able to read every document of Engineering wiki \(\s*12 now, and all added later\)/);
    expect(confirm).toHaveTextContent(/people without an account and people who may not read this project/);
    expect(confirm).toHaveTextContent(/publishes every page in the scope of the source that its Confluence account can read and that has no page restriction, including pages in spaces only some groups may read/);
    expect(sent).toEqual([]);

    fireEvent.click(within(confirm).getByRole('button', { name: 'Cancel' }));
    expect(sent).toEqual([]);
    fireEvent.click(screen.getByRole('button', { name: 'Continue' }));
    fireEvent.click(screen.getByRole('button', { name: 'Make public' }));

    await waitFor(() => expect(sent).toEqual([{ audience: 2, expectedAudience: 0 }]));
    expect(await screen.findByText('Public')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it.each([
    [0, 1, 'Continue'],
    [0, 2, 'Continue'],
    [1, 2, 'Continue'],
    [1, 0, 'Save'],
    [2, 0, 'Save'],
    [2, 1, 'Save'],
    // An audience this version does not know.
    [7, 1, 'Continue'],
  ])('from audience %i to %i, the next step is %s', async (from, to, button) => {
    const sent = audienceServer(from);
    renderTab(true);
    await chooseAudience(to);

    fireEvent.click(screen.getByRole('button', { name: button }));

    if (button === 'Continue') {
      expect(await screen.findByText('You can change it back, but not what someone has already read.')).toBeInTheDocument();
      expect(sent).toEqual([]);
    } else {
      await waitFor(() => expect(sent).toEqual([{ audience: to, expectedAudience: from }]));
    }
  });

  it('asks before opening a source to signed-in users, and takes a public one back at once', async () => {
    const sent = audienceServer(0);
    const view = renderTab(true);
    await chooseAudience(1);
    fireEvent.click(screen.getByRole('button', { name: 'Continue' }));
    expect(screen.getByRole('dialog')).toHaveTextContent(/Every signed-in user/);
    expect(sent).toEqual([]);
    view.unmount();

    const narrowed = audienceServer(2);
    renderTab(true);
    await chooseAudience(0);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(narrowed).toEqual([{ audience: 0, expectedAudience: 2 }]));
  });

  it("shows the server's refusal of an audience change in the dialog", async () => {
    audienceServer(2);
    mswServer.use(
      http.put('*/beacon/api/knowledge-sources/31/audience', () =>
        HttpResponse.json({ title: 'Not allowed here.', status: 403 }, { status: 403 }),
      ),
    );
    renderTab(true);
    await chooseAudience(0);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await within(screen.getByRole('dialog')).findByText(/Not allowed here/)).toBeInTheDocument();
  });

  it('reads the source again when someone else changed it, so opening it then takes the confirmation', async () => {
    const sent = audienceServer(2);
    renderTab(true);
    await chooseAudience(1);

    // Meanwhile another curator restricts the source to the project.
    const later = audienceServer(0);
    const title = 'Someone else changed the audience of this source in the meantime.';
    mswServer.use(
      http.put(
        '*/beacon/api/knowledge-sources/31/audience',
        () => HttpResponse.json({ title, status: 409 }, { status: 409, headers: { 'Content-Type': 'application/problem+json' } }),
        { once: true },
      ),
    );
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    const dialog = screen.getByRole('dialog');
    expect(await within(dialog).findByText(title)).toBeInTheDocument();
    expect(screen.getByLabelText(/^Audience/)).toHaveValue('0');

    fireEvent.change(screen.getByLabelText(/^Audience/), { target: { value: '1' } });
    fireEvent.click(screen.getByRole('button', { name: 'Continue' }));
    expect(screen.getByRole('dialog')).toHaveTextContent(/Every signed-in user/);
    fireEvent.click(screen.getByRole('button', { name: 'Open to signed-in users' }));

    await waitFor(() => expect(later).toEqual([{ audience: 1, expectedAudience: 0 }]));
    expect(sent).toEqual([]);
  });

  it('shows the audience to a reader, without the control', async () => {
    audienceServer(2);
    renderTab(false);

    expect(await screen.findByText('Public')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /change audience/i })).not.toBeInTheDocument();
  });

  it('removes a source after the confirmation, and the row is gone after the list is read again', async () => {
    let removed = false;
    let deleteCalls = 0;
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page(removed ? [] : [source()]))),
      http.delete('*/beacon/api/knowledge-sources/31', () => {
        deleteCalls += 1;
        removed = true;
        return new HttpResponse(null, { status: 204 });
      }),
    );

    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Engineering wiki' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/This cannot be undone/)).toBeInTheDocument();
    expect(within(dialog).getByText(/Confluence itself is not changed/)).toBeInTheDocument();
    expect(deleteCalls).toBe(0);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Remove' }));

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('Knowledge source removed'));
    expect(deleteCalls).toBe(1);
    await waitFor(() => expect(screen.queryByText('Engineering wiki')).not.toBeInTheDocument());
  });

  it("shows the server's title on a 409 and keeps the row", async () => {
    const title = 'A sync of this knowledge source is queued or running: remove it once the sync has finished.';
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source()]))),
      http.delete('*/beacon/api/knowledge-sources/31', () =>
        HttpResponse.json(
          { title, status: 409 },
          { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    );

    renderTab(true);
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Engineering wiki' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Remove' }));

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(title));
    expect(toast.success).not.toHaveBeenCalled();
    expect(screen.getByText('Engineering wiki')).toBeInTheDocument();
  });

  it('hides removal without the permission, and disables it while a sync is stored as running', async () => {
    mswServer.use(http.get(LIST, () => HttpResponse.json(page([source({ lastSyncState: 1 })]))));

    const view = renderTab(false);
    expect(await screen.findByText('Engineering wiki')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove Engineering wiki' })).not.toBeInTheDocument();
    view.unmount();

    renderTab(true);
    expect(await screen.findByRole('button', { name: 'Remove Engineering wiki' })).toBeDisabled();
  });

  it('says a source was never synced', async () => {
    mswServer.use(http.get(LIST, () => HttpResponse.json(page([source()]))));
    renderTab(false);
    expect(await screen.findByText('Never synced')).toBeInTheDocument();
  });

  it('shows a failed last sync with the message for its code', async () => {
    mswServer.use(
      http.get(LIST, () =>
        HttpResponse.json(
          page([
            source({ lastSyncState: 3, lastSyncFailureCode: 'site_unauthorized', lastSyncFinishedTime: finished }),
          ]),
        ),
      ),
    );
    renderTab(false);
    expect(await screen.findByText('Failed')).toBeInTheDocument();
    expect(screen.getByText(/the token may have expired/)).toBeInTheDocument();
  });

  it('shows a succeeded last sync with its notices', async () => {
    mswServer.use(
      http.get(LIST, () =>
        HttpResponse.json(
          page([source({ lastSyncState: 2, lastSyncWarningCount: 2, lastSyncFinishedTime: finished })]),
        ),
      ),
    );
    renderTab(false);
    expect(await screen.findByText('Synced with 2 notices')).toBeInTheDocument();
  });

  it('says a skipped sync was skipped and why when the code is forbidden', async () => {
    mswServer.use(
      http.get(LIST, () =>
        HttpResponse.json(
          page([source({ lastSyncState: 4, lastSyncFailureCode: 'forbidden', lastSyncFinishedTime: finished })]),
        ),
      ),
    );
    renderTab(false);
    expect(await screen.findByText('Skipped')).toBeInTheDocument();
    expect(screen.getByText(/The sync was skipped: .*single sign-on/)).toBeInTheDocument();
  });
});

describe('ImportedDocumentsSection knowledge source documents', () => {
  const documents = [
    {
      id: 1,
      sourceKey: 'host',
      path: 'guides/returns.md',
      title: 'Returns policy',
      importedTime: '2026-12-01T08:00:00Z',
    },
    {
      id: 2,
      sourceKey: 'confluence:31',
      path: 'ENG/Runbook',
      title: 'Runbook',
      importedTime: '2026-12-01T08:00:00Z',
      knowledgeSourceId: 31,
      sourceUrl: 'https://example.atlassian.net/wiki/spaces/ENG/pages/123',
      sourceVersion: '7',
      sourceModifiedTime: '2026-11-30T08:00:00Z',
    },
    {
      id: 3,
      sourceKey: 'confluence:31',
      path: 'ENG/Unsafe',
      title: 'Unsafe link',
      importedTime: '2026-12-01T08:00:00Z',
      knowledgeSourceId: 31,
      sourceUrl: 'javascript:alert(1)',
      sourceVersion: '2',
      sourceModifiedTime: null,
    },
  ];

  it('links a knowledge source page over https only, in a new tab, and shows its version', () => {
    renderWithProviders(<ImportedDocumentsSection projectId={5} documents={documents} isError={false} />);

    const links = screen.getAllByRole('link');
    expect(links).toHaveLength(1);
    expect(links[0]).toHaveAttribute('href', 'https://example.atlassian.net/wiki/spaces/ENG/pages/123');
    expect(links[0]).toHaveAttribute('target', '_blank');
    expect(links[0]).toHaveAttribute('rel', 'noopener noreferrer');
    expect(screen.getByText('Version 7')).toBeInTheDocument();
    expect(screen.getByText('Version 2')).toBeInTheDocument();
    expect(screen.getByText('guides/returns.md')).toBeInTheDocument();
  });
});

describe('waiting for review', () => {
  const REVIEW = '*/beacon/api/projects/5/knowledge-suggestions';

  const suggestion = (overrides: Record<string, unknown> = {}) => ({
    id: 90,
    kind: 1,
    question: 'How do I export an invoice?',
    answer: null,
    link: null,
    reportCount: 4,
    createdTime: '2026-12-01T08:00:00Z',
    lastReportedTime: '2026-12-02T08:00:00Z',
    ...overrides,
  });

  function renderReview(canCurate = true) {
    return renderWithProviders(
      <KnowledgeTab
        projectId={5}
        canManage={false}
        confluenceEnabled={false}
        questionAnswersEnabled
        suggestionsEnabled
        canCurate={canCurate}
      />,
    );
  }

  function serve(...items: unknown[]) {
    const requested: URL[] = [];
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([]))),
      http.get(PAIRS, () => HttpResponse.json(page([]))),
      http.get(REVIEW, ({ request }) => {
        requested.push(new URL(request.url));
        return HttpResponse.json(page(items));
      }),
    );
    return requested;
  }

  it('is neither shown nor requested for a reader', async () => {
    const requested = serve(suggestion());

    renderReview(false);

    expect(await screen.findByText('No questions and answers yet')).toBeInTheDocument();
    expect(screen.queryByText('Waiting for review')).not.toBeInTheDocument();
    expect(requested).toHaveLength(0);
  });

  it('shows submitted text as plain text, with its count, and filters by kind', async () => {
    const requested = serve(
      suggestion(),
      suggestion({ id: 91, kind: 2, question: 'Who approves?', answer: '**Ask** <b>me</b>', link: 'https://example.com/x', reportCount: 1 }),
    );

    renderReview();

    const table = await screen.findByRole('table', { name: 'Waiting for review' });
    expect(await within(table).findByText('How do I export an invoice?')).toBeInTheDocument();
    expect(within(table).getByText('4')).toBeInTheDocument();
    expect(within(table).getByText('None yet')).toBeInTheDocument();
    expect(within(table).getByText('**Ask** <b>me</b>')).toBeInTheDocument();
    expect(within(table).getByText('https://example.com/x')).toBeInTheDocument();
    expect(within(table).queryByRole('link')).not.toBeInTheDocument();
    expect(requested[0].searchParams.has('kind')).toBe(false);

    fireEvent.click(screen.getByText('Gaps'));
    await waitFor(() => expect(requested.at(-1)?.searchParams.get('kind')).toBe('1'));
  });

  it('saves a gap without an answer, but accepts it only with one', async () => {
    const sent: { path: string; body: unknown }[] = [];
    serve(suggestion());
    mswServer.use(
      http.put(`${REVIEW}/90`, async ({ request }) => {
        sent.push({ path: 'save', body: await request.json() });
        return new HttpResponse(null, { status: 204 });
      }),
      http.post(`${REVIEW}/90/accept`, async ({ request }) => {
        sent.push({ path: 'accept', body: await request.json() });
        return HttpResponse.json({ documentId: 70, reindexFailed: false, indexingPending: false });
      }),
    );

    renderReview();
    fireEvent.click(await screen.findByRole('button', { name: 'Review How do I export an invoice?' }));
    let dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Accept' }));
    expect(await within(dialog).findByText('Enter the answer.')).toBeInTheDocument();
    expect(sent).toEqual([]);

    fireEvent.click(within(dialog).getByRole('button', { name: 'Save for later' }));
    await waitFor(() =>
      expect(sent).toEqual([{ path: 'save', body: { question: 'How do I export an invoice?', answer: '', link: null } }]),
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: 'Review How do I export an invoice?' }));
    dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(/^Answer/), { target: { value: ' Choose Export. ' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Accept' }));
    await waitFor(() =>
      expect(sent[1]).toEqual({
        path: 'accept',
        body: { question: 'How do I export an invoice?', answer: 'Choose Export.', link: null },
      }),
    );
    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('Question added'));
  });

  it('keeps the form open with the reason when the suggestion no longer waits', async () => {
    serve(suggestion({ kind: 2, answer: 'Choose Export.' }));
    mswServer.use(
      http.post(`${REVIEW}/90/accept`, () =>
        HttpResponse.json({ title: 'This suggestion is not waiting for a review.', status: 404 }, { status: 404 }),
      ),
    );

    renderReview();
    fireEvent.click(await screen.findByRole('button', { name: 'Review How do I export an invoice?' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Accept' }));

    expect(await within(dialog).findByText('This suggestion is not waiting for a review.')).toBeInTheDocument();
  });

  it('dismisses after a confirmation', async () => {
    let dismissed = 0;
    serve(suggestion());
    mswServer.use(
      http.delete(`${REVIEW}/90`, () => {
        dismissed += 1;
        return new HttpResponse(null, { status: 204 });
      }),
    );

    renderReview();
    fireEvent.click(await screen.findByRole('button', { name: 'Dismiss How do I export an invoice?' }));
    const dialog = await screen.findByRole('dialog');
    expect(dismissed).toBe(0);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Dismiss' }));

    await waitFor(() => expect(dismissed).toBe(1));
  });
});
