import type { ApiResult } from '@ui/api/http';
import type { Store } from './store';
import { dayMs, isoMinus, policy } from './policy';
import type { SyncCall } from './syncApi';
import type { SyncCase, SyncRequest, SyncResponse } from './types';

export type SyncFailure =
  | { ok: false; reason: 'network' }
  | { ok: false; reason: 'rateLimited'; retryAfterMs: number }
  | { ok: false; reason: 'unauthorized'; code: string | null }
  | { ok: false; reason: 'error'; status: number; code: string | null };

export type SyncOutcome = { ok: true; changed: string[]; removed: string[]; first: boolean } | SyncFailure;

export interface SyncDeps {
  store: Store;
  call: SyncCall;
  now: () => Date;
  // Files of images that belonged to removed cases.
  forget?: (files: string[]) => Promise<void>;
  // Cases that were stored or replaced (the previews are fetched for them).
  stored?: (cases: SyncCase[]) => void;
  pageLimit?: number;
}

const maxPages = 2000;
const unique = (values: string[]) => [...new Set(values)];

type Failed = Extract<ApiResult<SyncResponse>, { ok: false }> & { retryAfterSeconds?: number };

function failureOf(result: Failed): SyncFailure {
  if (result.status === 0) return { ok: false, reason: 'network' };
  if (result.status === 401) return { ok: false, reason: 'unauthorized', code: result.code };
  if (result.status === 429) return { ok: false, reason: 'rateLimited', retryAfterMs: Math.min((result.retryAfterSeconds ?? 0) * 1000 || policy.rateLimitedMs, policy.retryAfterCapMs) };
  return { ok: false, reason: 'error', status: result.status, code: result.code };
}

// One sync, as docs/api-for-ui.md 7n and ADR 0003 describe it:
//  - position, viewed and limit are fixed when the sync starts and sent unchanged on every page (the server binds them into the cursor); a case
//    opened meanwhile goes into the next sync;
//  - only a null cursor ends the paging (a page may be short or empty); the position is stored with the last page, never before;
//  - every case is a whole replacement (idempotent: the server sends some cases again);
//  - what the phone holds and neither the server's visible list nor the opened cases name is deleted, but only when the list was sent;
//  - the ids the list names and the phone lacks are fetched with `ids`, 50 at a time;
//  - 400 Sync.InvalidCursor restarts the paging once, 400 Sync.InvalidPosition drops the position once (a first sync).
export function createSyncEngine(deps: SyncDeps) {
  const { store } = deps;
  const limit = deps.pageLimit ?? policy.pageLimit;

  const protectedOpened = (now: Date) => store.openedIds(policy.viewedMax, isoMinus(now, policy.viewedKeepDays * dayMs));

  async function fetchMissing(ids: string[], changed: Set<string>, removed: Set<string>, now: Date): Promise<SyncFailure | null> {
    for (let i = 0; i < ids.length; i += policy.fetchBatch) {
      const result = await deps.call({ ids: ids.slice(i, i + policy.fetchBatch) });
      if (!result.ok) return failureOf(result);
      if (result.data.cases.length > 0) {
        await store.putCases(result.data.cases, now.toISOString());
        deps.stored?.(result.data.cases);
        for (const c of result.data.cases) changed.add(c.id);
      }

      if (result.data.gone.length > 0) {
        const files = await store.imagesOfCases(result.data.gone);
        await store.removeCases(result.data.gone);
        await deps.forget?.(files.map((f) => f.file));
        for (const id of result.data.gone) removed.add(id);
      }
    }

    return null;
  }

  // The last page: deletions, the visible list, the position, all in one transaction, then the cases the list names that are not held yet.
  async function finish(page: SyncResponse, visible: { hash: string; ids: string[] | null } | null, gone: string[], changed: Set<string>, removed: Set<string>, started: Date): Promise<SyncFailure | null> {
    const held = await store.caseIds();
    const opened = new Set(await protectedOpened(deps.now()));
    const listed = visible?.ids ?? (visible ? await store.visibleIds() : null);
    const toDelete = new Set(gone);
    // By the list the server named, or the stored one when its hash is unchanged: a held case that is neither listed nor opened is not checked by the server any more.
    if (listed) {
      const named = new Set(listed);
      for (const id of held) if (!named.has(id) && !opened.has(id)) toDelete.add(id);
    }

    const deletions = [...toDelete].filter((id) => held.includes(id));
    const extra = [
      ...(visible?.ids ? store.visibleStatements(visible.hash, visible.ids) : []),
      store.metaStatement('position', page.position),
      store.metaStatement('lastSyncOn', started.toISOString()),
    ];
    const files = await store.imagesOfCases(deletions);
    await store.removeCases(deletions, extra);
    for (const id of deletions) {
      removed.add(id);
      changed.delete(id);
    }

    await deps.forget?.(files.map((f) => f.file));
    if (listed) {
      const have = new Set(await store.caseIds());
      const missing = unique(listed).filter((id) => !have.has(id));
      if (missing.length > 0) return fetchMissing(missing, changed, removed, started);
    }

    return null;
  }

  async function run(): Promise<SyncOutcome> {
    const started = deps.now();
    let position = await store.getMeta<string>('position');
    const visibleHash = await store.getMeta<string>('visibleHash');
    const viewed = await protectedOpened(started);
    const first = position === null;
    const changed = new Set<string>();
    const removed = new Set<string>();
    let visible: { hash: string; ids: string[] | null } | null = null;
    let gone: string[] = [];
    let cursor: string | null = null;
    let restartedCursor = false;
    let droppedPosition = false;
    let pages = 0;

    for (;;) {
      if (++pages > maxPages) return { ok: false, reason: 'error', status: 0, code: 'Sync.TooManyPages' };
      const request: SyncRequest = { limit, ...(position ? { position } : {}), ...(cursor ? { cursor } : {}), ...(viewed.length ? { viewed } : {}) };
      if (!cursor && visibleHash && position) request.visibleHash = visibleHash;
      const result = await deps.call(request);
      if (!result.ok) {
        if (result.status === 400 && result.code === 'Sync.InvalidCursor' && !restartedCursor) {
          restartedCursor = true;
          cursor = null;
          visible = null;
          gone = [];
          continue;
        }

        if (result.status === 400 && result.code === 'Sync.InvalidPosition' && !droppedPosition) {
          droppedPosition = true;
          position = null;
          cursor = null;
          visible = null;
          gone = [];
          await store.setMetaMany({ position: null, visibleHash: null });
          continue;
        }

        return failureOf(result);
      }

      const page = result.data;
      // Fail closed: an answer that is not a complete sync answer confirms nothing, deletes nothing and does not move the position.
      if (!cursor && !page.visible) return { ok: false, reason: 'error', status: 200, code: 'Sync.BadAnswer' };
      if (page.cursor === null && !page.position) return { ok: false, reason: 'error', status: 200, code: 'Sync.BadAnswer' };
      if (page.visible && !cursor) visible = page.visible;
      gone = gone.concat(page.gone);
      if (page.cases.length > 0) {
        await store.putCases(page.cases, started.toISOString());
        deps.stored?.(page.cases);
        for (const c of page.cases) changed.add(c.id);
      }

      if (page.cursor === null) {
        const failure = await finish(page, visible, gone, changed, removed, started);
        return failure ?? { ok: true, changed: [...changed], removed: [...removed], first: first || droppedPosition };
      }

      if (page.cursor === cursor) return { ok: false, reason: 'error', status: 0, code: 'Sync.CursorStuck' };
      cursor = page.cursor;
    }
  }

  // The live event named a case: only that case, no position, no visible list.
  async function fetchCases(ids: string[]): Promise<SyncOutcome> {
    const changed = new Set<string>();
    const removed = new Set<string>();
    const failure = await fetchMissing(unique(ids), changed, removed, deps.now());
    if (failure) return failure;
    return { ok: true, changed: [...changed], removed: [...removed], first: false };
  }

  return { run, fetchCases };
}

export type SyncEngine = ReturnType<typeof createSyncEngine>;
