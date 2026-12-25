import { beforeEach, describe, expect, it, vi } from 'vitest';
import { http, HttpResponse } from 'msw';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { toast } from 'sonner';
import { mswServer } from '../../../vitest.setup';
import { renderWithProviders } from '@/test/render';
import { KnowledgeTab } from './KnowledgeTab';

vi.mock('sonner', () => ({
  toast: { success: vi.fn(), error: vi.fn(), warning: vi.fn() },
}));

// Vitest cannot send a jsdom form with a file in it: the form's fields go out as JSON instead.
vi.mock('@/lib/csrf', async (original) => {
  const actual = await original<typeof import('@/lib/csrf')>();
  return {
    ...actual,
    beaconFetch: (input: RequestInfo, init?: RequestInit) => {
      if (!(init?.body instanceof FormData)) {
        return actual.beaconFetch(input, init);
      }
      const file = init.body.get('file') as File;
      return actual.beaconFetch(input, { ...init, body: JSON.stringify({ file: file.name, replace: init.body.get('replace'), expectedAudience: init.body.get('expectedAudience') }) });
    },
  };
});

const LIST = '*/beacon/api/projects/5/knowledge-sources';
const DOCUMENTS = '*/beacon/api/upload-sources/41/documents';
const UPLOADS = '*/beacon/api/upload-sources/41/uploads';

const SUCCEEDED = 2;
const FAILED = 3;

function source(overrides: Record<string, unknown> = {}) {
  return {
    id: 41,
    type: 4,
    name: 'Contracts',
    baseUrl: null,
    spaceKeys: [],
    pushKey: null,
    apiKeyIds: [],
    labelFilter: [],
    rootPageId: null,
    disabledTime: null,
    audience: 0,
    createdTime: '2026-12-20T10:00:00Z',
    documentCount: 1,
    lastSyncState: null,
    ...overrides,
  };
}

function page(items: unknown[]) {
  return { items, totalCount: items.length, pageCount: items.length === 0 ? 0 : 1 };
}

const terms = { id: 90, fileName: 'terms.docx', title: 'Payment terms', contentBytes: 4096, uploadedTime: '2026-12-21T10:00:00Z' };

function task(state: number, overrides: Record<string, unknown> = {}) {
  return { taskId: 77, jobId: 'job-9', state, createdTime: '2026-12-24T09:00:00Z', startedTime: null, finishedTime: null, failureCode: null, warningCount: 0, ...overrides };
}

function renderTab(canManage = true, uploadsEnabled = true) {
  return renderWithProviders(<KnowledgeTab projectId={5} canManage={canManage} confluenceEnabled={false} uploadsEnabled={uploadsEnabled} />);
}

async function openFiles() {
  fireEvent.click(await screen.findByRole('button', { name: 'Files of Contracts' }));
  return screen.findByRole('dialog', { name: 'Files of Contracts' });
}

function choose(dialog: HTMLElement, name = 'terms.docx') {
  fireEvent.change(within(dialog).getByLabelText(/^File(?!s)/), { target: { files: [new File(['x'], name)] } });
}

/** The fields of each form sent. */
function acceptUploads(refuseFirst = false) {
  const sent: unknown[] = [];
  mswServer.use(
    http.post(UPLOADS, async ({ request }) => {
      sent.push(await request.json());
      if (refuseFirst && sent.length === 1) {
        return HttpResponse.json({ title: 'The source already holds it.', status: 409, code: 'document_exists' }, { status: 409 });
      }
      return HttpResponse.json({ taskId: 77, jobId: 'job-9', state: 0 }, { status: 202 });
    }),
  );
  return sent;
}

beforeEach(() => {
  vi.mocked(toast.success).mockClear();
  vi.mocked(toast.warning).mockClear();
  mswServer.use(
    http.get('*/beacon/api/csrf', () => HttpResponse.json({ token: 'test-token' })),
    http.get(LIST, () => HttpResponse.json(page([source()]))),
    http.get(DOCUMENTS, () => HttpResponse.json(page([terms]))),
  );
});

describe('upload sources', () => {
  it('lists the source without edit, test or sync, and offers a reader no change', async () => {
    const { unmount } = renderTab();
    const row = (await screen.findByText('Contracts')).closest('[role="row"], tr') as HTMLElement;
    expect(within(row).getByRole('button', { name: 'Files of Contracts' })).toBeInTheDocument();
    expect(within(row).queryByRole('button', { name: /^(Edit|Sync|Test)/ })).not.toBeInTheDocument();
    unmount();

    renderTab(false);
    expect(await screen.findByText('Contracts')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Files of Contracts' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add upload source' })).not.toBeInTheDocument();
  });

  it('offers nothing on a source while uploads are turned off', async () => {
    renderTab(true, false);

    expect(await screen.findByText('Turned off on this server')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Files of Contracts' })).not.toBeInTheDocument();
  });

  it('adds a source by its name, after checking it', async () => {
    const created = vi.fn();
    mswServer.use(
      http.post('*/beacon/api/projects/5/upload-sources', async ({ request }) => {
        created(await request.json());
        return HttpResponse.json({ knowledgeSourceId: 42 });
      }),
    );
    renderTab();
    fireEvent.click(await screen.findByRole('button', { name: 'Add upload source' }));

    fireEvent.click(screen.getByRole('button', { name: 'Add source' }));
    expect(await screen.findByText('Enter a name.')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/^Name/), { target: { value: ' Handbooks ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add source' }));

    await waitFor(() => expect(created).toHaveBeenCalledWith({ name: 'Handbooks' }));
  });

  it('uploads a file, follows it, and says how much was left out', async () => {
    const sent = acceptUploads();
    mswServer.use(http.get(`${UPLOADS}/77`, () => HttpResponse.json(task(SUCCEEDED, { warningCount: 2 }))));
    renderTab();
    const dialog = await openFiles();
    expect(await within(dialog).findByText('Payment terms')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Upload' })).toBeDisabled();

    choose(dialog);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload' }));

    await waitFor(() => expect(toast.warning).toHaveBeenCalledWith(expect.stringContaining('2 parts were left out')));
    expect(sent).toEqual([{ file: 'terms.docx', replace: 'false', expectedAudience: '0' }]);
  });

  it('stays open while a file is read, so its refusal is seen', async () => {
    acceptUploads();
    let state = task(0);
    mswServer.use(http.get(`${UPLOADS}/77`, () => HttpResponse.json(state)));
    renderTab();
    const dialog = await openFiles();
    choose(dialog);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload' }));

    expect(await within(dialog).findByText('Keep this window open until the file has been read.')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Close' })).toBeDisabled();
    expect(within(dialog).getByRole('button', { name: 'Close dialog' })).toBeDisabled();
    fireEvent.keyDown(within(dialog).getByLabelText(/^File(?!s)/), { key: 'Escape' });
    expect(dialog).toBeInTheDocument();

    state = task(FAILED, { failureCode: 'no_text' });
    expect(await within(dialog).findByText(/The file holds no text to read/, {}, { timeout: 5000 })).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Close' }));
    expect(dialog).not.toBeInTheDocument();
  });

  it('replaces a document only after a second press', async () => {
    const sent = acceptUploads(true);
    mswServer.use(http.get(`${UPLOADS}/77`, () => HttpResponse.json(task(SUCCEEDED))));
    renderTab();
    const dialog = await openFiles();
    choose(dialog);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload' }));

    expect(await within(dialog).findByText('Replace terms.docx?')).toBeInTheDocument();
    expect(sent).toEqual([{ file: 'terms.docx', replace: 'false', expectedAudience: '0' }]);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Replace' }));

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('terms.docx uploaded'));
    expect(sent).toEqual([
      { file: 'terms.docx', replace: 'false', expectedAudience: '0' },
      { file: 'terms.docx', replace: 'true', expectedAudience: '0' },
    ]);
  });

  it('says why a file was refused, at once or by its task', async () => {
    mswServer.use(
      http.post(UPLOADS, () => HttpResponse.json({ title: 'PDF files are not supported yet.', status: 400, code: 'pdf_not_supported' }, { status: 400 })),
    );
    renderTab();
    const dialog = await openFiles();
    choose(dialog, 'a.pdf');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload' }));
    expect(await within(dialog).findByText('PDF files are not supported yet.')).toBeInTheDocument();

    acceptUploads();
    mswServer.use(http.get(`${UPLOADS}/77`, () => HttpResponse.json(task(FAILED, { failureCode: 'no_text' }))));
    choose(dialog);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload' }));
    expect(await within(dialog).findByText(/The file holds no text to read/)).toBeInTheDocument();
  });

  it('asks for another file name, not for a replacement, when the database refuses the name', async () => {
    acceptUploads();
    mswServer.use(http.get(`${UPLOADS}/77`, () => HttpResponse.json(task(FAILED, { failureCode: 'file_name_conflict' }))));
    renderTab();
    const dialog = await openFiles();
    choose(dialog);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload' }));

    expect(await within(dialog).findByText(/Rename the file and upload it again/)).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Replace' })).not.toBeInTheDocument();
  });

  it('says who will read the file, by the audience of the source', async () => {
    mswServer.use(http.get(LIST, () => HttpResponse.json(page([source({ audience: 2 })]))));
    renderTab();

    expect(within(await openFiles()).getByText(/This source is public: anyone/)).toBeInTheDocument();
  });

  it('says who will read the file as the list says it now, not as it was when the dialog opened', async () => {
    acceptUploads();
    mswServer.use(http.get(`${UPLOADS}/77`, () => HttpResponse.json(task(SUCCEEDED))));
    renderTab();
    const dialog = await openFiles();
    expect(within(dialog).getByText(/People and agents who can read this project/)).toBeInTheDocument();

    mswServer.use(http.get(LIST, () => HttpResponse.json(page([source({ audience: 2 })]))));
    choose(dialog);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload' }));

    expect(await within(dialog).findByText(/This source is public: anyone/)).toBeInTheDocument();
  });

  it('asks again when the source is open to others by the time the file is sent', async () => {
    const sent: unknown[] = [];
    mswServer.use(
      http.post(UPLOADS, async ({ request }) => {
        const form = (await request.json()) as { expectedAudience: string };
        sent.push(form);
        return form.expectedAudience === '2'
          ? HttpResponse.json({ taskId: 77, jobId: 'job-9', state: 0 }, { status: 202 })
          : HttpResponse.json({ title: 'Changed.', status: 409, code: 'audience_changed' }, { status: 409 });
      }),
      http.get(`${UPLOADS}/77`, () => HttpResponse.json(task(SUCCEEDED))),
    );
    renderTab();
    const dialog = await openFiles();
    choose(dialog);
    mswServer.use(http.get(LIST, () => HttpResponse.json(page([source({ audience: 2 })]))));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload' }));

    expect(await within(dialog).findByText('Who can read this source changed')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Upload' })).not.toBeInTheDocument();
    expect(sent).toHaveLength(1);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload for these readers' }));

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('terms.docx uploaded'));
    expect(sent).toEqual([
      { file: 'terms.docx', replace: 'false', expectedAudience: '0' },
      { file: 'terms.docx', replace: 'false', expectedAudience: '2' },
    ]);
  });

  it('asks again, and still replaces, when the audience changed while the file was read', async () => {
    const sent: unknown[] = [];
    mswServer.use(
      http.post(UPLOADS, async ({ request }) => {
        sent.push(await request.json());
        return sent.length === 1
          ? HttpResponse.json({ title: 'It exists.', status: 409, code: 'document_exists' }, { status: 409 })
          : HttpResponse.json({ taskId: 75 + sent.length, jobId: 'job-9', state: 0 }, { status: 202 });
      }),
      http.get(`${UPLOADS}/77`, () => HttpResponse.json(task(FAILED, { failureCode: 'audience_changed' }))),
      http.get(`${UPLOADS}/78`, () => HttpResponse.json(task(SUCCEEDED, { taskId: 78 }))),
    );
    renderTab();
    const dialog = await openFiles();
    choose(dialog);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Upload' }));
    const replace = await within(dialog).findByRole('button', { name: 'Replace' });
    mswServer.use(http.get(LIST, () => HttpResponse.json(page([source({ audience: 1 })]))));
    fireEvent.click(replace);

    const again = await within(dialog).findByRole('button', { name: 'Upload for these readers' });
    expect(within(dialog).getByText(/and replace the document with this name\?/)).toBeInTheDocument();
    fireEvent.click(again);

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('terms.docx uploaded'));
    expect(sent.at(-1)).toEqual({ file: 'terms.docx', replace: 'true', expectedAudience: '1' });
  });

  it('takes no file while the source is disabled', async () => {
    mswServer.use(
      http.get(LIST, () => HttpResponse.json(page([source({ disabledTime: '2026-12-22T10:00:00Z' })]))),
      http.get(DOCUMENTS, () => HttpResponse.json(page([]))),
    );
    renderTab();
    const dialog = await openFiles();

    expect(within(dialog).getByLabelText(/^File(?!s)/)).toBeDisabled();
    expect(await within(dialog).findByText('Not shown while the source is disabled')).toBeInTheDocument();
  });

  it('deletes a document only after it is confirmed', async () => {
    const deleted = vi.fn();
    mswServer.use(
      http.delete(`${DOCUMENTS}/90`, () => {
        deleted();
        return new HttpResponse(null, { status: 204 });
      }),
    );
    renderTab();
    const dialog = await openFiles();
    fireEvent.click(await within(dialog).findByRole('button', { name: 'Delete terms.docx' }));
    expect(deleted).not.toHaveBeenCalled();

    const confirm = await screen.findByRole('dialog', { name: 'Delete document' }).catch(() => screen.findByRole('alertdialog'));
    fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));

    await waitFor(() => expect(deleted).toHaveBeenCalledOnce());
  });
});
