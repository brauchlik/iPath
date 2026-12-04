import { beforeEach, describe, expect, it } from 'vitest';
import { memoryDatabaseHost } from '../../src/platform/memoryDatabase';
import { openStore, type Store } from '../../src/offline/store';
import { createSyncEngine } from '../../src/offline/syncEngine';
import type { SyncCall } from '../../src/offline/syncApi';
import { dayMs } from '../../src/offline/policy';
import { comment, syncCase } from '../helpers/fixtures';
import { nodeSqlJs } from '../helpers/platform';
import { createSyncServer } from '../helpers/syncServer';

let store: Store;
let server: ReturnType<typeof createSyncServer>;
let clock: Date;
let call: SyncCall;
const forgotten: string[] = [];

const engine = (pageLimit = 25) =>
  createSyncEngine({ store, call, now: () => clock, pageLimit, forget: (files) => { forgotten.push(...files); return Promise.resolve(); } });
const held = async () => (await store.caseIds()).sort();
const networkDown = { ok: false as const, status: 0, code: null, errors: {} };

beforeEach(async () => {
  store = await openStore(await memoryDatabaseHost(nodeSqlJs).open());
  server = createSyncServer();
  call = server.call;
  clock = new Date('2026-11-22T10:00:00Z');
  forgotten.length = 0;
});

describe('first sync', () => {
  it('run_firstSync_storesEveryCaseOfTheScopeAndThePosition', async () => {
    server.set(syncCase('a'));
    server.set(syncCase('b'));
    server.set(syncCase('x'), { inScope: false });
    const outcome = await engine().run();
    expect(outcome).toMatchObject({ ok: true, first: true });
    expect(await held()).toEqual(['a', 'b']);
    expect(await store.getMeta('position')).toMatch(/^p/);
    expect(await store.visibleIds()).toEqual(['a', 'b']);
    expect(await store.getMeta('lastSyncOn')).toBe(clock.toISOString());
  });

  it('run_pages_sendPositionViewedAndLimitUnchangedOnEveryPage', async () => {
    for (const id of ['a', 'b', 'c', 'd', 'e']) server.set(syncCase(id));
    await engine().run();
    await store.markOpened('a', clock.toISOString());
    server.advance();
    server.set(syncCase('a', { title: 'changed' }));
    server.set(syncCase('e', { title: 'changed' }));
    server.set(syncCase('c', { title: 'changed' }));
    server.calls.length = 0;
    await engine(1).run();
    const pages = server.calls.filter((c) => !c.ids);
    expect(pages.length).toBeGreaterThan(2);
    for (const page of pages) {
      expect(page.position).toBe(pages[0]!.position);
      expect(page.viewed).toEqual(['a']);
      expect(page.limit).toBe(1);
    }

    expect(pages[0]!.cursor).toBeUndefined();
    expect(pages.slice(1).every((p) => p.cursor !== undefined)).toBe(true);
  });

  it('run_nullCursorEndsTheSync_aPageThatDroppedACaseDoesNotEndItEarly', async () => {
    for (const id of ['a', 'b', 'c']) server.set(syncCase(id));
    server.dropOnSecondPage('b');
    const outcome = await engine(1).run();
    expect(outcome.ok).toBe(true);
    expect(await held()).toEqual(['a', 'b', 'c']);
  });

  it('run_failureOnALaterPage_doesNotStoreThePosition', async () => {
    for (const id of ['a', 'b', 'c']) server.set(syncCase(id));
    const real = server.call;
    let n = 0;
    call = (request) => (++n === 2 ? Promise.resolve(networkDown) : real(request));
    const outcome = await engine(1).run();
    expect(outcome).toEqual({ ok: false, reason: 'network' });
    expect(await store.getMeta('position')).toBeNull();
    call = real;
    expect((await engine(1).run()).ok).toBe(true);
    expect(await held()).toEqual(['a', 'b', 'c']);
  });
});

describe('later syncs', () => {
  it('run_secondSync_sendsOnlyChangesAndTheHashOfTheLastList', async () => {
    server.set(syncCase('a'));
    server.set(syncCase('b'));
    await engine().run();
    server.calls.length = 0;
    server.advance();
    server.set(syncCase('b', { title: 'new title' }));
    const outcome = await engine().run();
    expect(outcome).toMatchObject({ ok: true, changed: ['b'], first: false });
    expect(server.calls[0]!.visibleHash).toBeDefined();
    expect((await store.getCase('b'))?.details.title).toBe('new title');
    expect(await held()).toEqual(['a', 'b']);
  });

  it('run_sameChangeTwice_isIdempotent', async () => {
    server.set(syncCase('a', { comments: [comment('m1', 'text', '2026-11-21T10:00:00Z')], commentCount: 1 }));
    await engine().run();
    const before = JSON.stringify(await store.getCase('a'));
    await engine().run();
    expect(JSON.stringify(await store.getCase('a'))).toBe(before);
  });

  it('run_commentRemovedOnTheServer_theCaseIsReplacedAsAWhole', async () => {
    server.set(syncCase('a', { comments: [comment('m1', 'secret', '2026-11-21T10:00:00Z'), comment('m2', 'keep', '2026-11-21T11:00:00Z')], commentCount: 2 }));
    await engine().run();
    server.advance();
    server.set(syncCase('a', { comments: [comment('m1', 'secret', '2026-11-21T10:00:00Z', undefined, true), comment('m2', 'keep', '2026-11-21T11:00:00Z')], commentCount: 1 }));
    await engine().run();
    const stored = await store.getCase('a');
    expect(stored?.details.comments[0]?.removed).toBe(true);
    expect(stored?.details.comments[0]?.text).toBe('');
    expect((await store.listCases({ sort: 'newest', search: 'secret', offset: 0, limit: 5 })).length).toBe(0);
  });

  it('run_visibleListLosesACase_deletesItAlthoughNoRowChanged', async () => {
    server.set(syncCase('a'));
    server.set(syncCase('b'));
    await engine().run();
    await store.putImage({ path: '/api/images/p', caseId: 'b', kind: 'preview', file: 'file-b', size: 5, storedOn: '', usedOn: '' });
    server.advance();
    server.revoke('b');
    const outcome = await engine().run();
    expect(outcome).toMatchObject({ ok: true, removed: ['b'] });
    expect(await held()).toEqual(['a']);
    expect(forgotten).toEqual(['file-b']);
    expect(await store.images()).toEqual([]);
  });

  it('run_caseEntersTheScopeWithNoRowChange_isFetchedByIds', async () => {
    server.set(syncCase('a'));
    server.set(syncCase('j'), { inScope: false });
    server.advance(1000);
    await engine().run();
    server.advance(1000);
    server.joinScope('j');
    server.calls.length = 0;
    const outcome = await engine().run();
    expect(outcome).toMatchObject({ ok: true, changed: ['j'] });
    expect(server.calls.some((c) => c.ids?.[0] === 'j')).toBe(true);
    expect(await held()).toEqual(['a', 'j']);
  });

  it('run_missingIds_areFetchedFiftyAtATime', async () => {
    const ids = Array.from({ length: 120 }, (_, i) => `c${String(i).padStart(3, '0')}`);
    for (const id of ids) server.set(syncCase(id), { inScope: false });
    server.advance(1000);
    await engine().run();
    server.advance(1000);
    for (const id of ids) server.joinScope(id);
    server.calls.length = 0;
    await engine().run();
    expect(server.calls.filter((c) => c.ids).map((c) => c.ids!.length)).toEqual([50, 50, 20]);
    expect((await held()).length).toBe(120);
  });

  it('run_unchangedHash_aHeldCaseOutsideTheListAndOutsideViewedIsDeleted', async () => {
    server.set(syncCase('a'));
    await engine().run();
    await store.putCases([syncCase('stray')], clock.toISOString());
    server.advance();
    server.calls.length = 0;
    const outcome = await engine().run();
    expect(outcome).toMatchObject({ ok: true, removed: ['stray'] });
    expect(server.calls[0]?.visibleHash).toBeDefined();
    expect(await held()).toEqual(['a']);
  });

  it('run_unchangedHash_anOpenedCaseOutsideTheListStays', async () => {
    server.set(syncCase('a'));
    server.set(syncCase('o'), { inScope: false });
    await engine().run();
    await store.putCases([syncCase('o')], clock.toISOString());
    await store.markOpened('o', clock.toISOString());
    server.advance();
    await engine().run();
    expect(await held()).toEqual(['a', 'o']);
  });

  it('run_visibleListNotSent_failsClosed_nothingDeletedNothingConfirmed', async () => {
    server.set(syncCase('a'));
    server.set(syncCase('b'));
    await engine().run();
    const position = await store.getMeta('position');
    server.advance();
    server.revoke('b');
    const real = server.call;
    call = async (request) => {
      const answer = await real(request);
      if (answer.ok && answer.data.visible) answer.data.visible = null;
      return answer;
    };
    const outcome = await engine().run();
    expect(outcome).toMatchObject({ ok: false, code: 'Sync.BadAnswer' });
    expect(await held()).toEqual(['a', 'b']);
    expect(await store.getMeta('position')).toBe(position);
  });

  it('run_lastPageWithoutAPosition_failsClosed', async () => {
    server.set(syncCase('a'));
    const real = server.call;
    call = async (request) => {
      const answer = await real(request);
      if (answer.ok) answer.data.position = null;
      return answer;
    };
    expect(await engine().run()).toMatchObject({ ok: false, code: 'Sync.BadAnswer' });
    expect(await store.getMeta('lastSyncOn')).toBeNull();
    expect(await store.getMeta('position')).toBeNull();
  });
});

describe('viewed cases', () => {
  it('run_openedCaseOutsideTheScope_staysWhileTheServerStillShowsIt', async () => {
    server.set(syncCase('a'));
    server.set(syncCase('o'), { inScope: false });
    await engine().run();
    await store.putCases([syncCase('o')], clock.toISOString());
    await store.markOpened('o', clock.toISOString());
    server.advance();
    await engine().run();
    expect(await held()).toEqual(['a', 'o']);
    expect(server.calls.at(-1)?.viewed).toEqual(['o']);
  });

  it('run_goneViewedCase_isDeleted', async () => {
    server.set(syncCase('o'), { inScope: false });
    await store.putCases([syncCase('o')], clock.toISOString());
    await store.markOpened('o', clock.toISOString());
    server.revoke('o');
    await engine().run();
    expect(await held()).toEqual([]);
  });

  it('run_openedLongAgo_isNoLongerProtectedAndGoesWhenOutOfScope', async () => {
    server.set(syncCase('a'));
    server.set(syncCase('o'), { inScope: false });
    await store.putCases([syncCase('o')], clock.toISOString());
    await store.markOpened('o', new Date(clock.getTime() - 31 * dayMs).toISOString());
    await engine().run();
    expect(await held()).toEqual(['a']);
    expect(server.calls[0]!.viewed).toBeUndefined();
  });

  it('run_moreThan200Opened_sendsTheNewest200AndDropsTheRest', async () => {
    const ids = Array.from({ length: 205 }, (_, i) => `o${String(i).padStart(3, '0')}`);
    await store.putCases(ids.map((id) => syncCase(id)), clock.toISOString());
    for (const [i, id] of ids.entries()) await store.markOpened(id, new Date(clock.getTime() - (205 - i) * 1000).toISOString());
    server.set(syncCase('a'));
    for (const id of ids) server.set(syncCase(id), { inScope: false });
    await engine().run();
    expect(server.calls[0]!.viewed?.length).toBe(200);
    expect((await held()).length).toBe(201);
  });
});

describe('errors', () => {
  it('run_invalidCursor_restartsThePagingOnceThenFails', async () => {
    for (const id of ['a', 'b', 'c']) server.set(syncCase(id));
    const real = server.call;
    let bad = 1;
    call = (request) => (request.cursor && bad-- > 0 ? Promise.resolve({ ok: false, status: 400, code: 'Sync.InvalidCursor', errors: {} }) : real(request));
    expect((await engine(1).run()).ok).toBe(true);
    expect(await held()).toEqual(['a', 'b', 'c']);

    bad = 5;
    await store.setMeta('position', null);
    const outcome = await engine(1).run();
    expect(outcome).toMatchObject({ ok: false, reason: 'error', code: 'Sync.InvalidCursor' });
  });

  it('run_invalidPosition_dropsItAndSyncsFromTheStartOnce', async () => {
    server.set(syncCase('a'));
    await store.setMeta('position', 'garbage');
    await store.setMeta('visibleHash', 'old');
    const outcome = await engine().run();
    expect(outcome).toMatchObject({ ok: true, first: true });
    expect(await held()).toEqual(['a']);
  });

  it.each([
    ['rate', { ok: false, reason: 'rateLimited', retryAfterMs: 60_000 }],
    ['unauthorized', { ok: false, reason: 'unauthorized', code: 'Device.Refused' }],
    ['server', { ok: false, reason: 'error', status: 500, code: null }],
    ['network', { ok: false, reason: 'network' }],
  ] as const)('run_%s_isReportedAndKeepsTheCopy', async (kind, expected) => {
    server.set(syncCase('a'));
    await engine().run();
    server.failures.push(kind);
    expect(await engine().run()).toEqual(expected);
    expect(await held()).toEqual(['a']);
  });

  it('run_retryAfterHuge_isCappedAtFifteenMinutes', async () => {
    server.retryAfter(99_999_999);
    server.failures.push('rate');
    expect(await engine().run()).toEqual({ ok: false, reason: 'rateLimited', retryAfterMs: 15 * 60_000 });
  });

  it('run_retryAfter_isUsed', async () => {
    server.retryAfter(120);
    server.failures.push('rate');
    expect(await engine().run()).toEqual({ ok: false, reason: 'rateLimited', retryAfterMs: 120_000 });
  });
});

describe('fetch by ids (a live event names a case)', () => {
  it('fetchCases_storesTheCaseAndDeletesAGoneOne', async () => {
    server.set(syncCase('a'));
    server.set(syncCase('b'));
    await engine().run();
    server.advance();
    server.set(syncCase('a', { title: 'live' }));
    server.revoke('b');
    const outcome = await engine().fetchCases(['a', 'b']);
    expect(outcome).toMatchObject({ ok: true, changed: ['a'], removed: ['b'] });
    expect((await store.getCase('a'))?.details.title).toBe('live');
    expect(await held()).toEqual(['a']);
    expect(server.calls.at(-1)).toEqual({ ids: ['a', 'b'] });
  });
});
