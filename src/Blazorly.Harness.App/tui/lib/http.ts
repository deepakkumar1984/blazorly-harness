import {createHarnessCoreClient, type HarnessCoreClient, type HarnessCoreTransport} from '../../src/api/core-client';
import {describeError} from './format';

export class TuiApiError extends Error {
  readonly status: number;

  constructor(message: string, status = 0) {
    super(message);
    this.name = 'TuiApiError';
    this.status = status;
  }
}

type FetchLike = typeof fetch;

function normalizeBaseUrl(baseUrl: string): string {
  const trimmed = baseUrl.trim().replace(/\/+$/, '');
  if (!trimmed) throw new Error('host URL is required');
  return /^https?:\/\//i.test(trimmed) ? trimmed : `http://${trimmed}`;
}

/**
 * Fetch transport for the Ink TUI. It pairs with the same shared core client the browser UI
 * uses, but targets either the .NET launcher's embedded host or a user-supplied --url.
 */
export function createFetchTransport(
  baseUrl: string,
  token?: string,
  fetchImpl: FetchLike = globalThis.fetch,
): HarnessCoreTransport {
  const origin = normalizeBaseUrl(baseUrl);

  async function send<T>(method: string, url: string, body?: unknown, signal?: AbortSignal): Promise<T> {
    const headers: Record<string, string> = {Accept: 'application/json'};
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    if (token) headers.Authorization = `Bearer ${token}`;

    let response: Response;
    try {
      response = await fetchImpl(`${origin}${url}`, {
        method,
        headers,
        body: body === undefined ? undefined : JSON.stringify(body),
        signal,
      });
    } catch (error) {
      if (signal?.aborted) throw error;
      throw new TuiApiError(`Could not reach Blazorly at ${origin}: ${describeError(error)}`);
    }

    const text = await response.text();
    let parsed: unknown = null;
    if (text.length > 0) {
      try {
        parsed = JSON.parse(text);
      } catch {
        parsed = null;
      }
    }

    if (!response.ok) {
      const object = parsed && typeof parsed === 'object' ? (parsed as Record<string, unknown>) : null;
      const message =
        (typeof object?.error === 'string' && object.error) ||
        (typeof object?.detail === 'string' && object.detail) ||
        `Request failed (${response.status})`;
      throw new TuiApiError(message, response.status);
    }
    return (parsed ?? {}) as T;
  }

  return {
    request: (url, init) => send('GET', url, undefined, init?.signal ?? undefined),
    post: (url, body, signal) => send('POST', url, body, signal),
  };
}

export function createInkTuiClient(baseUrl: string, token?: string, fetchImpl: FetchLike = globalThis.fetch): HarnessCoreClient {
  return createHarnessCoreClient(createFetchTransport(baseUrl, token, fetchImpl));
}
