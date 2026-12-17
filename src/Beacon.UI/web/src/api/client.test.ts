import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/lib/api';
import { apiResult, beaconApi } from './client';

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

describe('beaconApi', () => {
  let fetchMock: ReturnType<typeof vi.fn<typeof fetch>>;

  beforeEach(() => {
    document.cookie = 'XSRF-TOKEN=token-1';
    fetchMock = vi.fn<typeof fetch>();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT';
  });

  function sent(index = 0): { url: URL; init: RequestInit; headers: Headers } {
    const [input, init] = fetchMock.mock.calls[index];
    return { url: new URL(input as string), init: init ?? {}, headers: new Headers(init?.headers) };
  }

  it('writes the query and leaves an undefined value out', async () => {
    fetchMock.mockResolvedValue(json({ totalCount: 0, items: [] }));

    await apiResult(
      beaconApi().GET('/beacon/api/mcp/audit', {
        params: { query: { from: '2026-12-01T00:00:00.000Z', to: '2026-12-02T00:00:00.000Z', page: 2, tool: undefined } },
      }),
    );

    const { url, init } = sent();
    expect(url.origin).toBe(window.location.origin);
    expect(url.pathname).toBe('/beacon/api/mcp/audit');
    expect(url.searchParams.get('from')).toBe('2026-12-01T00:00:00.000Z');
    expect(url.searchParams.get('page')).toBe('2');
    expect(url.searchParams.has('tool')).toBe(false);
    expect(init.method).toBe('GET');
    expect(init.body).toBeUndefined();
  });

  it('sends the same body again, with the new token, after an antiforgery refusal', async () => {
    fetchMock.mockImplementation(async input => {
      const url = String(input);
      if (url.endsWith('/beacon/api/csrf')) {
        document.cookie = 'XSRF-TOKEN=token-2';
        return json({});
      }
      const firstSend = fetchMock.mock.calls.filter(call => String(call[0]).includes('/query-folders')).length === 1;
      return firstSend ? json({ title: 'Antiforgery token validation failed' }, 400) : json({ id: 4 }, 201);
    });

    const result = await apiResult(beaconApi().POST('/beacon/api/query-folders', { body: { name: 'Finance', description: null, parentFolderId: null } }));

    const sends = fetchMock.mock.calls.filter(call => String(call[0]).includes('/query-folders'));
    expect(result).toEqual({ id: 4 });
    expect(sends).toHaveLength(2);
    expect(JSON.parse(sends[1][1]?.body as string)).toEqual({ name: 'Finance', description: null, parentFolderId: null });
    expect(new Headers(sends[1][1]?.headers).get('X-XSRF-TOKEN')).toBe('token-2');
  });

  it('sends a body as JSON with the antiforgery header and the session cookie', async () => {
    fetchMock.mockResolvedValue(json({ id: 3 }, 201));

    const result = await apiResult(beaconApi().POST('/beacon/api/query-folders', { body: { name: 'Finance', description: null, parentFolderId: null } }));

    const { init, headers } = sent();
    expect(result).toEqual({ id: 3 });
    expect(init.method).toBe('POST');
    expect(JSON.parse(init.body as string)).toEqual({ name: 'Finance', description: null, parentFolderId: null });
    expect(headers.get('Content-Type')).toBe('application/json');
    expect(headers.get('X-XSRF-TOKEN')).toBe('token-1');
    expect(init.credentials).toBe('include');
  });

  it('fills the path and sends no body for a mutation without one', async () => {
    fetchMock.mockResolvedValue(new Response(null, { status: 204 }));

    const result = await apiResult(beaconApi().DELETE('/beacon/api/query-folders/{id}', { params: { path: { id: 3 } } }));

    expect(result).toBeUndefined();
    expect(sent().url.pathname).toBe('/beacon/api/query-folders/3');
    expect(sent().init.body).toBeUndefined();
    expect(sent().headers.get('X-XSRF-TOKEN')).toBe('token-1');
  });

  it('throws an ApiError with the status and the body when the API refuses', async () => {
    const problem = { title: 'Conflict', detail: 'A folder with that name exists.', status: 409 };
    fetchMock.mockResolvedValue(json(problem, 409));

    const call = apiResult(beaconApi().POST('/beacon/api/query-folders', { body: { name: 'Finance', description: null, parentFolderId: null } }));

    await expect(call).rejects.toBeInstanceOf(ApiError);
    await expect(call).rejects.toMatchObject({ status: 409, body: JSON.stringify(problem) });
  });
});
