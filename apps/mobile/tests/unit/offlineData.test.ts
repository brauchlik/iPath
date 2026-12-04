import { beforeEach, describe, expect, it } from 'vitest';
import type { ApiResult } from '@ui/api/http';
import type { CaseComment, CaseDetails, CaseListItem, CasePage } from '@ui/api/types';
import { createOfflineData, type NetworkData, type OfflineDataLayer } from '../../src/data/offlineData';
import type { GroupSummary } from '@ui/api/types';
import { createOfflineManager, type OfflineManager } from '../../src/offline/manager';
import { asDetails, comment, documentNode, me, other, syncCase } from '../helpers/fixtures';
import { testPlatform } from '../helpers/platform';
import { createSyncServer } from '../helpers/syncServer';

let manager: OfflineManager;
let server: ReturnType<typeof createSyncServer>;
let data: OfflineDataLayer;
let calls: string[];
let net: { down: boolean; postStatus: number; serverCases: Map<string, CaseDetails>; serverList: CaseListItem[]; views: unknown[] };
const clock = new Date('2026-11-22T10:00:00Z');

const down = (): ApiResult<never> => ({ ok: false, status: 0, code: null, errors: {} });

function network(): NetworkData {
  return {
    cases: (groupId, query) => {
      calls.push(`cases:${groupId ?? ''}:${query.get('after') ?? ''}:${query.get('page') ?? ''}`);
      if (net.down) return Promise.resolve(down());
      const items = net.serverList.filter((i) => !groupId || i.groupId === groupId);
      const start = Number(query.get('after') ?? 0);
      const page = items.slice(start, start + 2);
      const next = start + 2 < items.length ? String(start + 2) : null;
      return Promise.resolve({ ok: true, status: 200, data: { items: page, page: 1, pageSize: 2, totalCount: items.length, unreadCount: 0, nextCursor: next } as CasePage });
    },
    caseDetails: (id) => {
      calls.push(`case:${id}`);
      if (net.down) return Promise.resolve(down());
      const found = net.serverCases.get(id);
      return Promise.resolve(found ? { ok: true, status: 200, data: found } : { ok: false, status: 404, code: 'Case.NotFound', errors: {} });
    },
    post: (caseId, text, _doc, _type, _morph, _form, id, view) => {
      calls.push(`post:${caseId}:${id}`);
      net.views.push(view ?? null);
      if (net.down) return Promise.resolve(down());
      if (net.postStatus !== 201) return Promise.resolve({ ok: false, status: net.postStatus, code: net.postStatus === 400 ? 'Comment.TextRequired' : 'X', errors: {} });
      return Promise.resolve({ ok: true, status: 201, data: comment(id ?? 'none', text, clock.toISOString(), me) as CaseComment });
    },
    markVisited: () => Promise.resolve({ ok: true, status: 204, data: undefined }),
    markGroupRead: () => Promise.resolve({ ok: true, status: 200, data: { count: 0 } }),
    loadMe: () => Promise.resolve(null),
    loadHome: () => Promise.resolve(),
    refreshCounts: () => Promise.resolve(),
    seedMe: () => undefined,
    seedHome: () => undefined,
    homeSnapshot: () => null,
  };
}

const item = (id: string, entered: string, groupId = 'group-a'): CaseListItem => ({ id, title: `Case ${id}`, state: 'Published', enteredOn: entered, owner: other, isNew: false, newComments: 0, groupId, groupName: 'G' });
const query = (params: Record<string, string> = {}) => new URLSearchParams({ sort: 'newest', pageSize: '2', page: '1', ...params });

beforeEach(async () => {
  server = createSyncServer();
  calls = [];
  net = { down: false, postStatus: 201, serverCases: new Map(), serverList: [], views: [] };
  manager = createOfflineManager({
    platform: testPlatform(),
    call: server.call,
    sendComment: () => Promise.resolve({ ok: true, status: 201, data: comment('sent', 't', clock.toISOString()) }),
    fetchPicture: () => Promise.resolve(null),
    now: () => clock,
  });
  await manager.bind('device-1');
  data = createOfflineData(manager, network(), { now: () => clock, accountId: () => me.userId, accountName: () => me.userName });
});

async function store(...ids: string[]) {
  for (const id of ids) server.set(syncCase(id, { enteredOn: `2026-11-1${ids.indexOf(id)}T10:00:00Z` }));
  await manager.requestSync('open');
}

describe('cases from the copy', () => {
  it('caseDetails_stored_answersFromTheCopyAtOnceAndAsksTheServerInTheBackground', async () => {
    await store('a');
    net.serverCases.set('a', { ...asDetails(syncCase('a')), title: 'Full answer', writableCommentTypes: ['Note'] });
    const first = await data.caseDetails('a');
    expect(first.ok && first.data.title).toBe('Case a');
    await new Promise((r) => setTimeout(r, 10));
    expect(calls).toContain('case:a');
    const second = await data.caseDetails('a');
    expect(second.ok && second.data.title).toBe('Full answer');
    expect(second.ok && second.data.writableCommentTypes).toEqual(['Note']);
    expect(manager.revisions.get('a')).toBeGreaterThan(0);
  });

  it('caseDetails_aSyncChangesTheCaseAfterTheFullAnswerWasRead_TheOlderFullAnswerIsNotGivenAgain', async () => {
    await store('a');
    net.serverCases.set('a', { ...asDetails(syncCase('a')), title: 'Full answer' });
    await data.caseDetails('a');
    await new Promise((r) => setTimeout(r, 10));
    const remembered = await data.caseDetails('a');
    expect(remembered.ok && remembered.data.title, 'within the minute and unchanged: the remembered answer').toBe('Full answer');
    // The case changes on the server (a new image, say) and the next sync brings it: the revision moves, the remembered answer is stale.
    server.set(syncCase('a', { title: 'Changed on the server', version: 2 }));
    await manager.requestSync('refresh');
    const after = await data.caseDetails('a');
    expect(after.ok && after.data.title).toBe('Changed on the server');
  });

  it('caseDetails_stored_offline_works', async () => {
    await store('a');
    net.down = true;
    manager.markReachable(false);
    const result = await data.caseDetails('a');
    expect(result.ok).toBe(true);
    expect(calls).not.toContain('case:a');
  });

  it('caseDetails_notStoredAndOffline_saysItNeedsAConnection', async () => {
    net.down = true;
    const result = await data.caseDetails('unknown');
    expect(result).toMatchObject({ ok: false, code: 'App.NeedsConnection' });
  });

  it('caseDetails_notStoredOnline_isFetchedStoredAsViewedAndSentWithTheNextSync', async () => {
    net.serverCases.set('far', asDetails(syncCase('far')));
    server.set(syncCase('far'), { inScope: false });
    const result = await data.caseDetails('far');
    expect(result.ok).toBe(true);
    const stored = await manager.store.getCase('far');
    expect(stored?.openedOn).toBe(clock.toISOString());
    server.calls.length = 0;
    await manager.requestSync('refresh');
    expect(server.calls[0]?.viewed).toEqual(['far']);
  });

  it('caseDetails_aDraftIsNotStored', async () => {
    net.serverCases.set('d', { ...asDetails(syncCase('d')), state: 'Draft' });
    await data.caseDetails('d');
    expect(await manager.store.getCase('d')).toBeNull();
  });

  it('caseDetails_serverSays404_theCopyIsDeleted', async () => {
    await store('a');
    await data.caseDetails('a');
    await new Promise((r) => setTimeout(r, 10));
    expect(await manager.store.getCase('a')).toBeNull();
  });

  it('caseDetails_locked_answersNothingFromTheCopy', async () => {
    await store('a');
    await manager.lockRefused();
    expect(await data.caseDetails('a')).toMatchObject({ ok: false, code: 'App.Locked' });
    expect(calls).not.toContain('case:a');
  });
});

describe('lists', () => {
  it('cases_firstPageFromTheCopy_thenTheServerWithoutTheCasesAlreadyShown', async () => {
    await store('a', 'b');
    net.serverList = [item('b', '2026-11-11T10:00:00Z'), item('a', '2026-11-10T10:00:00Z'), item('old1', '2026-09-01T10:00:00Z'), item('old2', '2026-08-01T10:00:00Z')];
    const first = await data.cases(null, query());
    expect(first.ok && first.data.items.map((i) => i.id)).toEqual(['b', 'a']);
    expect(first.ok && first.data.nextCursor).toBe('S:');
    expect(calls).toEqual([]);

    const second = await data.cases(null, query({ after: 'S:' }));
    expect(second.ok && second.data.items.map((i) => i.id)).toEqual(['old1', 'old2']);
    expect(second.ok && second.data.nextCursor).toBeNull();
  });

  it('cases_copyHasMoreThanAPage_usesCopyCursors', async () => {
    await store('a', 'b', 'c');
    const first = await data.cases(null, query());
    expect(first.ok && first.data.items.length).toBe(2);
    expect(first.ok && first.data.nextCursor).toBe('L:2');
    const second = await data.cases(null, query({ after: 'L:2' }));
    expect(second.ok && second.data.items.length).toBe(1);
  });

  it('cases_offline_endsWithOlderCasesNeedAConnection', async () => {
    await store('a');
    net.down = true;
    manager.markReachable(false);
    const page = await data.cases(null, query());
    expect(page.ok && page.data.items.map((i) => i.id)).toEqual(['a']);
    expect(page.ok && page.data.nextCursor).toBeNull();
    expect(data.olderNeedsConnection.value).toBe(true);
    await data.cases(null, query());
    expect(data.olderNeedsConnection.value).toBe(true);
  });

  it('cases_serverStopsAnsweringWhileScrolling_endsTheListInsteadOfFailing', async () => {
    await store('a');
    net.down = true;
    const page = await data.cases(null, query({ after: 'S:' }));
    expect(page.ok && page.data.items).toEqual([]);
    expect(data.olderNeedsConnection.value).toBe(true);
  });

  it('cases_searchOffline_findsStoredCases', async () => {
    server.set(syncCase('a', { title: 'Granuloma of the lung' }));
    server.set(syncCase('b', { title: 'Skin' }));
    await manager.requestSync('open');
    net.down = true;
    manager.markReachable(false);
    const page = await data.cases(null, query({ search: 'granuloma' }));
    expect(page.ok && page.data.items.map((i) => i.id)).toEqual(['a']);
  });

  it('cases_groupAndMineFilters', async () => {
    server.set(syncCase('a', { groupId: 'group-a', owner: me }));
    server.set(syncCase('b', { groupId: 'group-b', owner: other }));
    await manager.requestSync('open');
    const group = await data.cases('group-b', query());
    expect(group.ok && group.data.items.map((i) => i.id)).toEqual(['b']);
    const mine = await data.cases(null, query({ mine: 'true' }));
    expect(mine.ok && mine.data.items.map((i) => i.id)).toEqual(['a']);
  });

  it('cases_newList_asksTheServerFirstBecauseItOwnsWhatIsNew', async () => {
    await store('a');
    net.serverList = [{ ...item('x', '2026-11-20T10:00:00Z'), isNew: true }];
    const page = await data.cases(null, query({ new: 'true' }));
    expect(page.ok && page.data.items.map((i) => i.id)).toEqual(['x']);
    expect(calls[0]).toContain('cases:');
  });

  it('cases_newListOffline_usesTheNumbersTheLastServerListLeft', async () => {
    await store('a', 'b');
    net.serverList = [{ ...item('a', '2026-11-10T10:00:00Z'), isNew: true }];
    await data.cases(null, query({ new: 'true' }));
    net.down = true;
    manager.markReachable(false);
    const page = await data.cases(null, query({ new: 'true' }));
    expect(page.ok && page.data.items.map((i) => i.id)).toEqual(['a']);
    expect(data.olderNeedsConnection.value).toBe(true);
  });
});

describe('writing', () => {
  it('postComment_online_sendsWithAClientIdAndLeavesTheOutboxEmpty', async () => {
    await store('a');
    const result = await data.postComment('a', 'hello');
    expect(result).toMatchObject({ ok: true, status: 201 });
    expect(calls.some((c) => c.startsWith('post:a:') && c.length > 'post:a:'.length + 20)).toBe(true);
    expect(await manager.store.outbox()).toEqual([]);
  });

  it('postComment_offline_waitsInTheOutboxAndIsShownAsPending', async () => {
    await store('a');
    net.down = true;
    manager.markReachable(false);
    const result = await data.postComment('a', 'written in the tram');
    expect(result.ok && result.status).toBe(202);
    expect(result.ok && data.isPending(result.data.id)).toBe(true);
    const waiting = await data.pendingComments('a');
    expect(waiting).toMatchObject([{ text: 'written in the tram', status: 'waiting' }]);
    expect(manager.outboxCount.value).toBe(1);
    expect(calls.filter((c) => c.startsWith('post:'))).toEqual([]);
  });

  it('postComment_lineDropsDuringTheSend_staysWaitingWithTheSameId', async () => {
    await store('a');
    net.down = true;
    const result = await data.postComment('a', 'x');
    const id = result.ok ? result.data.id : '';
    expect(calls).toContain(`post:a:${id}`);
    expect((await manager.store.outbox())[0]?.id).toBe(id);
  });

  it('postComment_validationError_isReturnedToTheBoxAndNotKept', async () => {
    await store('a');
    net.postStatus = 400;
    const result = await data.postComment('a', 'x');
    expect(result).toMatchObject({ ok: false, status: 400, code: 'Comment.TextRequired' });
    expect(await manager.store.outbox()).toEqual([]);
  });

  it('postComment_serverBusy_staysWaiting', async () => {
    await store('a');
    net.postStatus = 503;
    const result = await data.postComment('a', 'x');
    expect(result.ok && result.status).toBe(202);
    expect((await manager.store.outbox()).length).toBe(1);
  });

  it('discardPending_removesIt', async () => {
    await store('a');
    net.down = true;
    manager.markReachable(false);
    const result = await data.postComment('a', 'x');
    await data.discardPending(result.ok ? result.data.id : '');
    expect(await data.pendingComments('a')).toEqual([]);
  });
});

// VIEW1-APP: a slide comment saves the area on screen; it goes with the post, or waits with the comment in the outbox.
describe('writing with a saved view', () => {
  const view = { x: 0.1, y: 0.2, width: 0.3, height: 0.25, thumbnail: '/9j/QUJD' };

  async function storeWithDocuments() {
    server.set(syncCase('a', { documents: [documentNode('slide', 'Wsi'), documentNode('pic', 'Image'), documentNode('doc', 'File')] }));
    await manager.requestSync('open');
  }

  it('postComment_onASlideWithAView_sendsTheViewWithThePost_andLeavesTheOutboxEmpty', async () => {
    await storeWithDocuments();

    const result = await data.postComment('a', 'here', 'slide', null, null, null, null, view);

    expect(result).toMatchObject({ ok: true, status: 201 });
    expect(net.views).toEqual([view]);
    expect(await manager.store.outbox()).toEqual([]);
  });

  it('postComment_withoutAView_sendsNone', async () => {
    await storeWithDocuments();

    await data.postComment('a', 'plain', 'slide');
    await data.postComment('a', 'on the case');

    expect(net.views).toEqual([null, null]);
  });

  it.each([['a plain image', 'pic'], ['a plain file', 'doc'], ['a document the copy does not know', 'unknown'], ['no document', null]])('postComment_aViewOn_%s_isNeverSent', async (_name, documentId) => {
    await storeWithDocuments();
    net.down = true;
    manager.markReachable(false);

    const result = await data.postComment('a', 'x', documentId, null, null, null, null, view);

    expect(result.ok && result.status).toBe(202);
    expect(result.ok && result.data.viewRegion).toBeNull();
    expect((await manager.store.outbox())[0]?.viewRegion).toBeNull();
    net.down = false;
    manager.markReachable(true);
    await data.postComment('a', 'y', documentId, null, null, null, null, view);
    expect(net.views.every((v) => v === null)).toBe(true);
  });

  it('postComment_offline_keepsTheRegionAndThePictureInTheOutbox_andShowsThemAsPending', async () => {
    await storeWithDocuments();
    net.down = true;
    manager.markReachable(false);

    const result = await data.postComment('a', 'written in the tram', 'slide', null, null, null, null, view);

    expect(result.ok && result.status).toBe(202);
    expect(result.ok && result.data.viewRegion).toEqual(view);
    expect(await data.pendingComments('a')).toMatchObject([{ text: 'written in the tram', documentId: 'slide', viewRegion: view, status: 'waiting' }]);
    expect(net.views).toEqual([]);
  });

  it('postComment_aViewOutOfRangeOrWithABadPicture_neverEntersTheOutboxAsItIs_theTextStillGoes', async () => {
    await storeWithDocuments();

    await data.postComment('a', 'out of range', 'slide', null, null, null, null, { x: 5, y: -1, width: 1e9, height: 0, thumbnail: view.thumbnail });
    await data.postComment('a', 'bad picture', 'slide', null, null, null, null, { x: 0.1, y: 0.1, width: 0.2, height: 0.2, thumbnail: '*'.repeat(60_000) });

    // Online both were sent at once: the first without a view, the second with its area and without the picture.
    expect(net.views).toEqual([null, { x: 0.1, y: 0.1, width: 0.2, height: 0.2 }]);
  });

  it('postComment_offlineWithoutAPicture_keepsTheRegionOnly', async () => {
    await storeWithDocuments();
    net.down = true;
    manager.markReachable(false);
    const noPicture = { x: 0.5, y: 0.5, width: 0.2, height: 0.2 };

    await data.postComment('a', 'x', 'slide', null, null, null, null, noPicture);

    expect((await data.pendingComments('a'))[0]?.viewRegion).toEqual(noPicture);
  });
});

// LIVE2: the stored group list follows the server; the follow-up of a counts-reset syncs only when the list changed.
describe('the stored group list', () => {
  const group = (id: string, unreadCount = 0): GroupSummary => ({
    id, name: `Group ${id}`, communityId: 'c1', communityName: 'Community', communitySlug: 'community', membershipMode: 'Inherit',
    access: { isMember: true, isModerator: false, canManage: false, canConfigure: false, canStartCase: true }, unreadCount, totalCount: 3,
  });
  let memory: GroupSummary[];
  let layer: OfflineDataLayer;
  let refresher: () => Promise<boolean>;
  // The next refresh waits for this and then finds the list it carries in memory (what the shared store holds when that fetch ends).
  let fetchGate: { promise: Promise<GroupSummary[]> } | null;
  const gate = () => {
    let resolve!: (list: GroupSummary[]) => void;
    const promise = new Promise<GroupSummary[]>((r) => (resolve = r));
    fetchGate = { promise };
    return resolve;
  };

  beforeEach(async () => {
    memory = [group('a')];
    fetchGate = null;
    const stub: NetworkData = {
      ...network(),
      refreshCounts: async () => {
        const gate = fetchGate;
        fetchGate = null;
        if (gate) await gate.promise.then((list) => (memory = list));
      },
      homeSnapshot: () => ({ groups: structuredClone(memory), counts: { newCases: 0, newComments: 0 } }),
    };
    const original = manager.setGroupRefresher.bind(manager);
    manager.setGroupRefresher = (refresh) => {
      refresher = refresh;
      original(refresh);
    };
    layer = createOfflineData(manager, stub, { now: () => clock, accountId: () => me.userId, accountName: () => me.userName });
    await manager.store.setMeta('groups', [group('a')]);
  });

  it('refresher_theSameGroupsOnlyOtherNumbers_isFalseAndWritesNothing', async () => {
    memory = [group('a', 5)];
    expect(await refresher()).toBe(false);
    expect(await manager.store.getMeta<GroupSummary[]>('groups')).toEqual([group('a')]);
  });

  it('refresher_aNewGroup_isTrueAndStoresTheList', async () => {
    memory = [group('a'), group('b')];
    expect(await refresher()).toBe(true);
    expect((await manager.store.getMeta<GroupSummary[]>('groups'))?.map((g) => g.id)).toEqual(['a', 'b']);
  });

  it('refreshCounts_forThePersonsOwnRefresh_stillStoresTheNumbersOfAnUnchangedList', async () => {
    memory = [group('a', 5)];
    await layer.refreshCounts();
    expect((await manager.store.getMeta<GroupSummary[]>('groups'))?.[0]?.unreadCount).toBe(5);
  });
  // M2: two refreshes that overlap, answered out of order. (In the app the shared store keeps the newer list in memory; here memory is whatever the last
  // answer left, the worst case, so only the guard on the stored copy can keep the older list out.)
  it('refresh_twoOverlappingAnsweredOutOfOrder_theOlderAnswerIsNotStored', async () => {
    const answerOlder = gate();
    const older = refresher();
    const answerNewer = gate();
    const newer = refresher();
    answerNewer([group('a'), group('b')]);
    await newer;
    answerOlder([group('a')]);
    await older;
    expect((await manager.store.getMeta<GroupSummary[]>('groups'))?.map((g) => g.id)).toEqual(['a', 'b']);
  });

  it('refreshCounts_twoOverlappingAnsweredOutOfOrder_theOlderAnswerIsNotStored', async () => {
    const answerOlder = gate();
    const older = layer.refreshCounts();
    const answerNewer = gate();
    const newer = layer.refreshCounts();
    answerNewer([group('a'), group('b')]);
    await newer;
    answerOlder([group('a')]);
    await older;
    expect((await manager.store.getMeta<GroupSummary[]>('groups'))?.map((g) => g.id)).toEqual(['a', 'b']);
  });
  // M3: the copy may be locked or wiped while the fetch is on its way; the answer must not be written into it then.
  it('refresh_theCopyIsLockedWhileTheFetchIsOnItsWay_nothingIsWritten', async () => {
    const answer = gate();
    const running = refresher();
    await manager.lockRefused();
    answer([group('a'), group('b')]);
    expect(await running).toBe(false);
    expect(await manager.store.getMeta<GroupSummary[]>('groups')).toEqual([group('a')]);
  });

  it('refreshCounts_theCopyIsLockedWhileTheFetchIsOnItsWay_nothingIsWritten', async () => {
    const answer = gate();
    const running = layer.refreshCounts();
    await manager.lockRefused();
    answer([group('a'), group('b')]);
    await running;
    expect(await manager.store.getMeta<GroupSummary[]>('groups')).toEqual([group('a')]);
  });

  it('refresh_theCopyIsClosedWhileTheFetchIsOnItsWay_nothingIsWrittenAndNothingThrows', async () => {
    const answer = gate();
    const running = refresher();
    await manager.wipeData();
    answer([group('a'), group('b')]);
    expect(await running).toBe(false);
    expect(manager.phase.value).toBe('closed');
  });
});
