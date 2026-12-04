import { apiUrl, transport } from '@ui/api/transport';
import type { ApiResult } from '@ui/api/http';
import type { SyncRequest, SyncResponse } from './types';

export type SyncCall = (request: SyncRequest) => Promise<ApiResult<SyncResponse> & { retryAfterSeconds?: number }>;

// The answer as the engine reads it: a field the server leaves out (a null it does not write) is null, a list it leaves out is empty. The engine tests
// "cursor === null" to end the paging and must never see undefined.
// A 200 that is not a sync answer (an empty object, no JSON, no case list) is a failure, not an empty sync.
export function isSyncAnswer(request: SyncRequest, json: unknown): json is Partial<SyncResponse> {
  if (typeof json !== 'object' || json === null || Array.isArray(json)) return false;
  const answer = json as Partial<SyncResponse>;
  if (!Array.isArray(answer.cases)) return false;
  if (request.ids) return true;
  if (!request.cursor && (typeof answer.visible !== 'object' || answer.visible === null)) return false;
  const last = answer.cursor === undefined || answer.cursor === null;
  return !last || (typeof answer.position === 'string' && answer.position !== '');
}

export function normalise(answer: Partial<SyncResponse>): SyncResponse {
  const visible = answer.visible ?? null;
  return {
    serverTime: answer.serverTime ?? '',
    position: answer.position ?? null,
    cursor: answer.cursor ?? null,
    cases: answer.cases ?? [],
    visible: visible ? { hash: visible.hash, ids: visible.ids ?? null } : null,
    gone: answer.gone ?? [],
  };
}

// POST /api/sync with the device token. Its own fetch (not request()) because the answer's Retry-After matters here, and the answer can be large:
// no Accept-Encoding is set (a web view forbids it and decompresses the gzip the server sends for a first sync by itself).
export const postSync: SyncCall = async (body) => {
  const headers: Record<string, string> = { Accept: 'application/json, application/problem+json', 'Content-Type': 'application/json', ...transport().headers() };
  let response: Response;
  try {
    response = await fetch(apiUrl('/api/sync'), { method: 'POST', headers, body: JSON.stringify(body), credentials: 'omit', redirect: 'error', cache: 'no-store' });
  } catch {
    return { ok: false, status: 0, code: null, errors: {} };
  }

  const json = (await response.json().catch(() => undefined)) as unknown;
  if (response.ok) {
    if (!isSyncAnswer(body, json)) return { ok: false, status: 502, code: 'Sync.BadAnswer', errors: {} };
    return { ok: true, status: response.status, data: normalise(json) };
  }

  const code = typeof (json as { code?: unknown } | undefined)?.code === 'string' ? (json as { code: string }).code : null;
  if (response.status === 401) transport().onUnauthorized?.(code);
  const retry = Number(response.headers.get('Retry-After'));
  return { ok: false, status: response.status, code, errors: {}, ...(Number.isFinite(retry) && retry > 0 ? { retryAfterSeconds: retry } : {}) };
};
