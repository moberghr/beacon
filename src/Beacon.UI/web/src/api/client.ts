import createClient, { type Client } from 'openapi-fetch';
import { ApiError } from '@/lib/api';
import { beaconFetch } from '@/lib/csrf';
import type { paths } from './generated/beacon-api';

export type BeaconApiClient = Client<paths>;

let cachedClient: BeaconApiClient | undefined;

/**
 * The typed client of Beacon's REST API: `beaconApi().GET('/beacon/api/projects/{id}', { params: { path: { id } } })`.
 * Paths, parameters, bodies and results are checked against `openapi.json` (see `npm run codegen`). Requests go through
 * `beaconFetch` (the antiforgery token), and a response that is not a success throws an `ApiError` with its status and
 * body, as `fetchJson` does.
 */
export function beaconApi(): BeaconApiClient {
  if (cachedClient === undefined) {
    cachedClient = createClient<paths>({ baseUrl: window.location.origin, fetch: sendThroughBeaconFetch });
    cachedClient.use({
      async onResponse({ response }) {
        if (!response.ok) {
          throw new ApiError(response.status, await response.text());
        }
      },
    });
  }
  return cachedClient;
}

/** The result of a call: `await apiResult(beaconApi().GET(…))`. A failed call has already thrown. */
export async function apiResult<T>(call: Promise<{ data?: T }>): Promise<T> {
  return (await call).data as T;
}

// openapi-fetch hands over one Request. beaconFetch reads the method from its init and may send twice (a refreshed
// antiforgery token), so the request is taken apart: a Request's body can be read only once.
async function sendThroughBeaconFetch(request: Request): Promise<Response> {
  const hasBody = request.method !== 'GET' && request.method !== 'HEAD';
  const body = hasBody ? await request.text() : '';
  return beaconFetch(request.url, {
    method: request.method,
    headers: request.headers,
    body: body === '' ? undefined : body,
    signal: request.signal,
  });
}
