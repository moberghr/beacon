import { beforeEach, describe, expect, it, vi } from 'vitest';
import { http, HttpResponse } from 'msw';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { toast } from 'sonner';
import { mswServer } from '../../../vitest.setup';
import { renderWithProviders } from '@/test/render';
import { BackgroundTaskState, KnowledgeSourceType } from '@/lib/enums';
import { describeSyncFailure, KnowledgeTab } from './KnowledgeTab';

vi.mock('sonner', () => ({
  toast: { success: vi.fn(), error: vi.fn(), warning: vi.fn() },
}));

const LIST = '*/beacon/api/projects/5/knowledge-sources';

function website(overrides: Record<string, unknown> = {}) {
  return {
    id: 51,
    type: 5,
    name: 'Help pages',
    baseUrl: 'https://docs.example.com/sitemap.xml',
    websiteMode: 2,
    spaceKeys: [],
    pushKey: null,
    apiKeyIds: [],
    labelFilter: [],
    rootPageId: null,
    disabledTime: null,
    audience: 0,
    createdTime: '2026-12-20T10:00:00Z',
    documentCount: 12,
    lastSyncState: null,
    ...overrides,
  };
}

function serve(items: unknown[]) {
  mswServer.use(
    http.get(LIST, () => HttpResponse.json({ items, totalCount: items.length, pageCount: items.length === 0 ? 0 : 1 })),
  );
}

function renderTab(websitesEnabled = true) {
  return renderWithProviders(
    <KnowledgeTab projectId={5} canManage confluenceEnabled={false} websitesEnabled={websitesEnabled} />,
  );
}

describe('Website sources', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('adds a website from a start address or a sitemap', async () => {
    serve([]);
    const sent: unknown[] = [];
    mswServer.use(
      http.post('*/beacon/api/projects/5/website-sources', async ({ request }) => {
        sent.push(await request.json());
        return HttpResponse.json({ knowledgeSourceId: 51 }, { status: 201 });
      }),
    );
    renderTab();

    expect(await screen.findByText('Add a website to import its public pages into this project.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Add website' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a website' });
    fireEvent.change(within(dialog).getByLabelText(/^Name/), { target: { value: ' Help pages ' } });
    fireEvent.change(within(dialog).getByLabelText(/^Start address/), { target: { value: 'http://docs.example.com' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add website' }));
    expect(within(dialog).getByText(/Enter the address starting with https/)).toBeInTheDocument();
    expect(sent).toEqual([]);

    fireEvent.change(within(dialog).getByLabelText(/^How the pages are found/), { target: { value: '2' } });
    fireEvent.change(within(dialog).getByLabelText(/^Sitemap address/), {
      target: { value: 'https://docs.example.com/sitemap.xml' },
    });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add website' }));

    await waitFor(() =>
      expect(sent).toEqual([{ name: 'Help pages', baseUrl: 'https://docs.example.com/sitemap.xml', mode: 2 }]),
    );
  });

  it('lists a website with its host and tests it through its own route', async () => {
    serve([website()]);
    mswServer.use(
      http.post('*/beacon/api/website-sources/51/test', () =>
        HttpResponse.json({ success: false, status: 'robots_disallowed' }),
      ),
    );
    renderTab();

    expect(await screen.findByText('docs.example.com')).toBeInTheDocument();
    expect(screen.getByText('Pages of the sitemap')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Test connection of Help pages' }));

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith(
        "Help pages: The site's robots.txt does not allow Beacon to read this address.",
      ),
    );
  });

  it('edits a website and tests the values in the form', async () => {
    serve([website()]);
    const tested: unknown[] = [];
    const saved: unknown[] = [];
    mswServer.use(
      http.post('*/beacon/api/website-sources/51/test', async ({ request }) => {
        tested.push(await request.json());
        return HttpResponse.json({ success: true, status: 'ok' });
      }),
      http.put('*/beacon/api/website-sources/51', async ({ request }) => {
        saved.push(await request.json());
        return HttpResponse.json({ title: 'The site is not on the list of allowed hosts.' }, { status: 400 });
      }),
    );
    renderTab();

    fireEvent.click(await screen.findByRole('button', { name: 'Edit Help pages' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit website' });
    fireEvent.change(within(dialog).getByLabelText(/^How the pages are found/), { target: { value: '1' } });
    fireEvent.change(within(dialog).getByLabelText(/^Start address/), { target: { value: 'https://docs.example.com/' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Test connection' }));

    expect(await within(dialog).findByText('Connected. Beacon may read this address.')).toBeInTheDocument();
    expect(tested).toEqual([{ baseUrl: 'https://docs.example.com/', mode: 1 }]);

    fireEvent.click(within(dialog).getByRole('button', { name: 'Save changes' }));

    expect(await within(dialog).findByText('The website was not saved')).toBeInTheDocument();
    expect(saved).toEqual([{ name: 'Help pages', baseUrl: 'https://docs.example.com/', mode: 1 }]);
  });

  it('offers nothing for a website while the server has websites off', async () => {
    serve([website()]);
    renderTab(false);

    expect(await screen.findByText('Turned off on this server')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add website' })).not.toBeInTheDocument();
  });

  it('says what removing a website does, without credentials or Confluence', async () => {
    serve([website()]);
    renderTab();

    fireEvent.click(await screen.findByRole('button', { name: 'Remove Help pages' }));
    const dialog = await screen.findByRole('dialog', { name: 'Remove knowledge source' });

    expect(dialog).toHaveTextContent('The website itself is not changed');
    expect(dialog).not.toHaveTextContent(/Confluence|credentials/);
  });

  it.each([
    'site_unauthorized',
    'site_forbidden',
    'site_unreachable',
    'site_rate_limited',
    'site_error',
    'site_malformed',
    'site_moved',
    'site_robots_disallowed',
    'site_robots_unreadable',
    'site_no_text',
    'site_no_pages',
  ])('explains %s for a website', (failureCode) => {
    const text = describeSyncFailure({ state: BackgroundTaskState.Failed, failureCode }, KnowledgeSourceType.Website);

    expect(text).not.toMatch(/Confluence|token/);
    expect(text).not.toBe(describeSyncFailure({ state: BackgroundTaskState.Failed, failureCode: 'no_such_code' }));
  });
});
