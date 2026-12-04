import type { ApiResult } from '@ui/api/http';
import type { SyncCall } from '../../src/offline/syncApi';
import type { SyncCase, SyncRequest, SyncResponse } from '../../src/offline/types';

interface Entry {
  value: SyncCase;
  changedAt: number;
  inScope: boolean;
  viewable: boolean;
}

// A stand-in for POST /api/sync that keeps the final contract: position, viewed and limit are bound into the cursor (a changed one is
// 400 Sync.InvalidCursor), the position and the cursor are opaque, pages go by case id, the visible list carries a hash and is left out when the
// phone's hash is current, `gone` answers viewed and fetched ids that are not viewable, fetch mode answers exactly the ids.
export function createSyncServer() {
  const entries = new Map<string, Entry>();
  let clock = 1000;
  const calls: SyncRequest[] = [];
  const failures: ('network' | 'rate' | 'unauthorized' | 'server')[] = [];
  let dropAfterFirstPage: string | null = null;
  let retryAfter: number | undefined;

  const hashOf = (ids: string[]) => `h${ids.length}:${ids.join(',')}`;
  const scopeIds = () => [...entries].filter(([, e]) => e.inScope && e.viewable).map(([id]) => id).sort();

  const fail = (status: number, code: string | null, extra: object = {}): ApiResult<SyncResponse> & { retryAfterSeconds?: number } => ({ ok: false, status, code, errors: {}, ...extra });

  const call: SyncCall = (request) => {
    calls.push(structuredClone(request));
    const failure = failures.shift();
    if (failure === 'network') return Promise.resolve(fail(0, null));
    if (failure === 'rate') return Promise.resolve(fail(429, null, retryAfter ? { retryAfterSeconds: retryAfter } : {}));
    if (failure === 'unauthorized') return Promise.resolve(fail(401, 'Device.Refused'));
    if (failure === 'server') return Promise.resolve(fail(500, null));
    const ok = (data: SyncResponse) => Promise.resolve({ ok: true as const, status: 200, data });
    const serverTime = String(clock);

    if (request.ids) {
      const cases = request.ids.filter((id) => entries.get(id)?.viewable).map((id) => entries.get(id)!.value);
      const gone = request.ids.filter((id) => !entries.get(id)?.viewable);
      return ok({ serverTime, position: null, cursor: null, cases, visible: null, gone });
    }

    const limit = request.limit ?? 25;
    const bind = `${request.position ?? ''}|${(request.viewed ?? []).join(',')}|${limit}`;
    let after = '';
    if (request.cursor) {
      const [boundTo, last] = request.cursor.split('#');
      if (boundTo !== bind) return Promise.resolve(fail(400, 'Sync.InvalidCursor'));
      after = last ?? '';
    }

    if (request.position && !request.position.startsWith('p')) return Promise.resolve(fail(400, 'Sync.InvalidPosition'));
    const since = request.position ? Number(request.position.slice(1)) : null;
    const viewed = new Set(request.viewed ?? []);
    const candidates = [...entries]
      .filter(([, e]) => e.viewable && (e.inScope || viewed.has(e.value.id)) && (since === null || e.changedAt >= since))
      .map(([id]) => id)
      .sort()
      .filter((id) => id > after);
    const page = candidates.slice(0, limit);
    const scanned = page.at(-1) ?? after;
    if (dropAfterFirstPage && request.cursor && entries.get(dropAfterFirstPage)) {
      const dropped = dropAfterFirstPage;
      dropAfterFirstPage = null;
      page.splice(0, page.length, ...page.filter((id) => id !== dropped));
    }

    const more = candidates.length > limit;
    const last = scanned;
    const ids = scopeIds();
    const hash = hashOf(ids);
    const first = !request.cursor;
    return ok({
      serverTime,
      position: more ? null : `p${clock}`,
      cursor: more ? `${bind}#${last}` : null,
      cases: page.map((id) => entries.get(id)!.value),
      visible: first ? { hash, ids: request.visibleHash === hash ? null : ids } : null,
      gone: first ? [...viewed].filter((id) => !entries.get(id)?.viewable) : [],
    });
  };

  return {
    call,
    calls,
    failures,
    set(value: SyncCase, options: { inScope?: boolean; viewable?: boolean } = {}) {
      clock += 1;
      const previous = entries.get(value.id);
      entries.set(value.id, { value, changedAt: clock, inScope: options.inScope ?? previous?.inScope ?? true, viewable: options.viewable ?? previous?.viewable ?? true });
    },
    // The row does not move (leaving a group, a deleted row): only the visible list tells.
    revoke(id: string) {
      const entry = entries.get(id);
      if (entry) entry.viewable = false;
    },
    leaveScope(id: string) {
      const entry = entries.get(id);
      if (entry) entry.inScope = false;
    },
    // A case enters the scope with no row changing (the person joined a group): only the visible list tells.
    joinScope(id: string) {
      const entry = entries.get(id);
      if (entry) entry.inScope = true;
    },
    dropOnSecondPage(id: string) {
      dropAfterFirstPage = id;
    },
    advance(by = 10) {
      clock += by;
    },
    retryAfter(seconds: number | undefined) {
      retryAfter = seconds;
    },
  };
}
