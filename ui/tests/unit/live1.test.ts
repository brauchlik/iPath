// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file, vue/require-prop-types */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createLiveCounts, currentPostedSeq, filesChanged, forgetLive, handleLiveEvent, livePause, postedCases } from '../../src/content/liveUpdates';
import { openLiveStream, openSharedLiveStream, type ChannelLike, type EventSourceLike, type LiveEvent, type TabEnvironment } from '../../src/notifications/liveStream';

const getGroupCounts = vi.fn();
const getMyGroups = vi.fn();
const getMyCounts = vi.fn();
const getMyHiddenCases = vi.fn();
const getCases = vi.fn();
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getGroupCounts: (...args: unknown[]) => getGroupCounts(...args) as unknown,
  getMyGroups: (...args: unknown[]) => getMyGroups(...args) as unknown,
  getMyCounts: (...args: unknown[]) => getMyCounts(...args) as unknown,
  getMyHiddenCases: (...args: unknown[]) => getMyHiddenCases(...args) as unknown,
  getCases: (...args: unknown[]) => getCases(...args) as unknown,
}));

const route = { path: '/groups/g1', fullPath: '/groups/g1', query: {} };
vi.mock('vue-router', () => ({
  useRoute: () => route,
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() }),
}));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ refresh: vi.fn() }) }));

const { useGroups } = await import('../../src/content/useGroups');
const { default: CaseList } = await import('../../src/components/CaseList.vue');

class FakeSource implements EventSourceLike {
  listeners = new Map<string, ((event: MessageEvent<string>) => void)[]>();
  closed = false;

  addEventListener(type: string, listener: (event: MessageEvent<string>) => void) {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
  }

  close() {
    this.closed = true;
  }

  emit(type: string, data = '') {
    for (const listener of this.listeners.get(type) ?? []) listener(new MessageEvent(type, { data }));
  }
}

describe('openLiveStream: the live events', () => {
  it('liveEvents_IdsOnlyHandedOn_ExtraFieldsAndGarbageDropped', () => {
    const source = new FakeSource();
    const live = vi.fn();
    openLiveStream({ count: vi.fn(), notification: vi.fn(), live }, () => source);

    source.emit('case-posted', '{"groupId":"g1","caseId":"c1","title":"secret"}');
    source.emit('comment-posted', '{"groupId":"g1","caseId":"c2"}');
    source.emit('case-visited', '{"caseId":"c3"}');
    source.emit('counts-reset', '{}');
    source.emit('case-files-changed', '{"groupId":"g1","caseId":"c4","fileName":"secret.svs"}');
    source.emit('case-files-changed', '{"caseId":"c9"}');
    source.emit('case-posted', '{"caseId":"c9"}');
    source.emit('comment-posted', 'not json');

    expect(live.mock.calls.map((call) => call[0] as LiveEvent)).toEqual([
      { type: 'case-posted', groupId: 'g1', caseId: 'c1' },
      { type: 'comment-posted', groupId: 'g1', caseId: 'c2' },
      { type: 'case-visited', caseId: 'c3' },
      { type: 'counts-reset' },
      { type: 'case-files-changed', groupId: 'g1', caseId: 'c4' },
    ]);
  });

  it('caseFilesChanged_IsRecordedForThePageAndTouchesNoCount', () => {
    vi.useFakeTimers();
    try {
      forgetLive();
      handleLiveEvent({ type: 'case-files-changed', groupId: 'g1', caseId: 'c4' });
      const first = filesChanged.value;
      handleLiveEvent({ type: 'case-files-changed', groupId: 'g1', caseId: 'c4' });

      expect(first).toEqual({ seq: expect.any(Number) as number, caseId: 'c4' });
      expect(filesChanged.value!.seq).toBeGreaterThan(first!.seq);
      vi.advanceTimersByTime(livePause * 2);
      expect(getGroupCounts).not.toHaveBeenCalled();
      expect(getMyCounts).not.toHaveBeenCalled();
    } finally {
      vi.useRealTimers();
      forgetLive();
    }
  });

  it('reconnect_AfterADrop_IsReportedOnceAndNotTheFirstOpen', () => {
    const source = new FakeSource();
    const reconnected = vi.fn();
    const state = vi.fn();
    openLiveStream({ count: vi.fn(), notification: vi.fn(), reconnected, state }, () => source);

    source.emit('open');
    expect(reconnected).not.toHaveBeenCalled();
    source.emit('error');
    source.emit('open');
    source.emit('open');

    expect(reconnected).toHaveBeenCalledTimes(1);
    expect(state.mock.calls.map((call) => call[0] as string)).toEqual(['open', 'down', 'open', 'open']);
  });

  it('replaced_ReportedAndClosed_NoReconnectAfterwards', () => {
    const source = new FakeSource();
    const reconnected = vi.fn();
    const state = vi.fn();
    openLiveStream({ count: vi.fn(), notification: vi.fn(), reconnected, state }, () => source);

    source.emit('replaced', '{}');
    source.emit('open');

    expect(state).toHaveBeenCalledWith('replaced');
    expect(source.closed).toBe(true);
    expect(reconnected).not.toHaveBeenCalled();
  });

  it('sharedStream_LiveEventsAndReconnect_ReachTheOtherTabsOverTheChannel', () => {
    const source = new FakeSource();
    const channels: { posted: unknown[]; listeners: ((event: MessageEvent<unknown>) => void)[] }[] = [];
    const environment: TabEnvironment = {
      lock: (_name, _signal, held) => held(),
      channel: () => {
        const own = { posted: [] as unknown[], listeners: [] as ((event: MessageEvent<unknown>) => void)[] };
        channels.push(own);
        return {
          postMessage: (message) => own.posted.push(message),
          addEventListener: (_type, listener) => own.listeners.push(listener),
          close: () => undefined,
        } satisfies ChannelLike;
      },
    };
    const holder = vi.fn();
    const other = vi.fn();
    const otherReconnected = vi.fn();
    openSharedLiveStream('a1', { count: vi.fn(), notification: vi.fn(), live: holder }, () => source, environment);
    openSharedLiveStream('a1', { count: vi.fn(), notification: vi.fn(), live: other, reconnected: otherReconnected }, () => null, environment);

    source.emit('case-posted', '{"groupId":"g1","caseId":"c1"}');
    source.emit('error');
    source.emit('open');
    for (const message of channels[0]!.posted) for (const listener of channels[1]!.listeners) listener(new MessageEvent('message', { data: message }));

    expect(holder).toHaveBeenCalledWith({ type: 'case-posted', groupId: 'g1', caseId: 'c1' });
    expect(other).toHaveBeenCalledWith({ type: 'case-posted', groupId: 'g1', caseId: 'c1' });
    expect(otherReconnected).toHaveBeenCalledTimes(1);
  });
});

describe('openSharedLiveStream: tabs without the EventSource', () => {
  const makeChannels = () => {
    const boxes: { posted: unknown[]; listeners: ((event: MessageEvent<unknown>) => void)[] }[] = [];
    const channel = () => {
      const own = { posted: [] as unknown[], listeners: [] as ((event: MessageEvent<unknown>) => void)[] };
      boxes.push(own);
      return {
        postMessage: (message: unknown) => own.posted.push(message),
        addEventListener: (_type: 'message', listener: (event: MessageEvent<unknown>) => void) => own.listeners.push(listener),
        close: () => undefined,
      } satisfies ChannelLike;
    };
    const deliver = (from: number, to: number) => {
      for (const message of boxes[from]!.posted.splice(0)) for (const listener of boxes[to]!.listeners) listener(new MessageEvent('message', { data: message }));
    };
    return { boxes, channel, deliver };
  };

  it('holderStreamDownAndUp_StateReachesTheOtherTab', () => {
    const source = new FakeSource();
    const { channel, deliver } = makeChannels();
    const environment: TabEnvironment = { lock: (_n, _s, held) => held(), channel };
    openSharedLiveStream('a2', { count: vi.fn(), notification: vi.fn() }, () => source, environment);
    const state = vi.fn();
    openSharedLiveStream('a2', { count: vi.fn(), notification: vi.fn(), state }, () => null, { lock: () => new Promise(() => undefined), channel });

    source.emit('error');
    source.emit('open');
    deliver(0, 1);

    expect(state.mock.calls.map((call) => call[0] as string)).toEqual(['down', 'open']);
  });

  it('lockHandedOver_NewHolderTakesTheSnapshot_FirstHolderDoesNot', async () => {
    const source = new FakeSource();
    const { channel, deliver } = makeChannels();
    let pass: (() => void) | null = null;
    const first: TabEnvironment = { lock: (_n, _s, held) => held(), channel };
    const second: TabEnvironment = { lock: (_n, _s, held) => new Promise((resolve) => { pass = () => resolve(held()); }), channel };
    const firstReconnected = vi.fn();
    const secondReconnected = vi.fn();
    openSharedLiveStream('a3', { count: vi.fn(), notification: vi.fn(), reconnected: firstReconnected }, () => source, first);
    openSharedLiveStream('a3', { count: vi.fn(), notification: vi.fn(), reconnected: secondReconnected }, () => new FakeSource(), second);
    source.emit('case-posted', '{"groupId":"g1","caseId":"c1"}');
    deliver(0, 1);

    pass!();
    await Promise.resolve();

    expect(firstReconnected).not.toHaveBeenCalled();
    expect(secondReconnected).toHaveBeenCalledTimes(1);
  });

  it('noEventSource_ReportsDown', () => {
    const state = vi.fn();
    openLiveStream({ count: vi.fn(), notification: vi.fn(), state }, () => null);

    expect(state).toHaveBeenCalledWith('down');
  });
});

describe('createLiveCounts: debounce and one request per group', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  const make = () => {
    const refreshGroup = vi.fn();
    const refreshAll = vi.fn();
    return { refreshGroup, refreshAll, live: createLiveCounts({ refreshGroup, refreshAll }) };
  };

  it('manyEventsOfOneGroup_RefetchThatGroupOnce_AfterThePause', () => {
    const { refreshGroup, refreshAll, live } = make();

    live.handle({ type: 'case-posted', groupId: 'g1', caseId: 'c1' });
    live.handle({ type: 'comment-posted', groupId: 'g1', caseId: 'c1' });
    live.handle({ type: 'case-posted', groupId: 'g1', caseId: 'c2' });
    vi.advanceTimersByTime(livePause - 1);
    expect(refreshGroup).not.toHaveBeenCalled();
    vi.advanceTimersByTime(1);

    expect(refreshGroup).toHaveBeenCalledTimes(1);
    expect(refreshGroup).toHaveBeenCalledWith('g1');
    expect(refreshAll).not.toHaveBeenCalled();
  });

  it('twoGroups_OneRequestEach', () => {
    const { refreshGroup, live } = make();

    live.handle({ type: 'case-posted', groupId: 'g1', caseId: 'c1' });
    live.handle({ type: 'comment-posted', groupId: 'g2', caseId: 'c2' });
    vi.advanceTimersByTime(livePause);

    expect(refreshGroup.mock.calls.map((call) => call[0] as string).sort()).toEqual(['g1', 'g2']);
  });

  it.each<LiveEvent>([{ type: 'counts-reset' }, { type: 'case-visited', caseId: 'c1' }])('event_%j_TakesTheWholeSnapshotOnce', (event) => {
    const { refreshGroup, refreshAll, live } = make();

    live.handle({ type: 'case-posted', groupId: 'g1', caseId: 'c1' });
    live.handle(event);
    live.handle(event);
    vi.advanceTimersByTime(livePause);

    expect(refreshAll).toHaveBeenCalledTimes(1);
    expect(refreshGroup).not.toHaveBeenCalled();
  });

  it('reconnect_RefetchesTheSnapshotOnce', () => {
    const { refreshAll, live } = make();

    live.reconnected();
    live.reconnected();
    vi.advanceTimersByTime(livePause * 3);

    expect(refreshAll).toHaveBeenCalledTimes(1);
  });

  it('stop_DropsWhatWasPending', () => {
    const { refreshGroup, live } = make();

    live.handle({ type: 'case-posted', groupId: 'g1', caseId: 'c1' });
    live.stop();
    vi.advanceTimersByTime(livePause * 2);

    expect(refreshGroup).not.toHaveBeenCalled();
  });
});

describe('useGroups.refreshGroup: the server counts, the client never does', () => {
  it('refreshGroup_ServerNumbers_ReplaceTheRowAndTheBadgesAsGiven', async () => {
    getMyGroups.mockResolvedValue({ ok: true, status: 200, data: [{ id: 'g1', name: 'G', communityId: 'k', communityName: 'K', communitySlug: 'k', membershipMode: 'Inherit', access: {}, unreadCount: 1, totalCount: 5 }] });
    getMyHiddenCases.mockResolvedValue({ ok: true, status: 200, data: [] });
    getMyCounts.mockResolvedValue({ ok: true, status: 200, data: { newCases: 1, newComments: 0 } });
    const store = useGroups();
    await store.ensure('acc-1', { reload: true });

    getGroupCounts.mockResolvedValue({ ok: true, status: 200, data: { groupId: 'g1', unreadCount: 7, totalCount: 9, totals: { newCases: 4, newComments: 3 } } });
    await store.refreshGroup('g1');

    expect(getGroupCounts).toHaveBeenCalledWith('g1');
    expect(store.groups.value?.[0]).toMatchObject({ unreadCount: 7, totalCount: 9 });
    expect(store.counts.value).toEqual({ newCases: 4, newComments: 3 });

    getGroupCounts.mockResolvedValue({ ok: true, status: 200, data: { groupId: 'g1', unreadCount: 7, totalCount: 9, totals: { newCases: 4, newComments: 3 } } });
    await store.refreshGroup('g1');
    expect(store.groups.value?.[0]).toMatchObject({ unreadCount: 7 });
    store.forget();
  });

  it('refreshGroup_Answer404_LeavesTheNumbers', async () => {
    getMyGroups.mockResolvedValue({ ok: true, status: 200, data: [{ id: 'g1', name: 'G', communityId: 'k', communityName: 'K', communitySlug: 'k', membershipMode: 'Inherit', access: {}, unreadCount: 2, totalCount: 5 }] });
    getMyHiddenCases.mockResolvedValue({ ok: true, status: 200, data: [] });
    getMyCounts.mockResolvedValue({ ok: true, status: 200, data: { newCases: 1, newComments: 0 } });
    const store = useGroups();
    await store.ensure('acc-2', { reload: true });

    getGroupCounts.mockResolvedValue({ ok: false, status: 404, code: null, errors: {} });
    await store.refreshGroup('g1');

    expect(store.groups.value?.[0]).toMatchObject({ unreadCount: 2, totalCount: 5 });
    store.forget();
  });
});

const mounted: { app: App; root: HTMLElement }[] = [];
const caseRow = (id: string) => ({ id, title: `Case ${id}`, state: 'Published', isNew: false, newComments: 0, owner: { userId: 'o', userName: 'Owner', city: null }, enteredOn: '2026-11-01T00:00:00Z', canOpen: true });
const page = (ids: string[]) => ({ ok: true, status: 200, data: { items: ids.map(caseRow), page: 1, pageSize: 25, totalCount: ids.length, unreadCount: 0, nextCursor: null } });
const flush = async () => {
  for (let i = 0; i < 6; i++) await nextTick();
};

function mountList(props: { kind: 'group' | 'newCases'; groupId?: string }) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(CaseList, props) });
  app.component('RouterLink', { props: ['to'], setup: (_props: unknown, { slots }: { slots: { default?: () => unknown } }) => () => h('a', {}, slots.default?.() as never) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: { 'shell.caseList.newCasesReload': '{n} new case, reload | {n} new cases, reload' } } })).mount(root);
  mounted.push({ app, root });
  return root;
}

describe('CaseList: "N new cases, reload"', () => {
  beforeEach(() => {
    window.matchMedia = ((query: string) => ({ matches: false, media: query, addEventListener: vi.fn(), removeEventListener: vi.fn() })) as unknown as typeof window.matchMedia;
    getCases.mockReset();
    getCases.mockResolvedValue(page(['c1', 'c2']));
    forgetLive();
  });
  afterEach(() => {
    for (const { app, root } of mounted.splice(0)) {
      app.unmount();
      root.remove();
    }
    forgetLive();
  });

  const rows = (root: HTMLElement) => [...root.querySelectorAll('[data-case]')].map((row) => row.getAttribute('data-case'));
  const line = (root: HTMLElement) => root.querySelector('[data-testid="new-cases-line"]');

  it('casePosted_ForTheShownGroup_ShowsTheLine_DedupedByCaseId_RowsUntouched', async () => {
    const root = mountList({ kind: 'group', groupId: 'g1' });
    await flush();
    expect(line(root)).toBeNull();

    handleLiveEvent({ type: 'case-posted', groupId: 'g1', caseId: 'n1' });
    handleLiveEvent({ type: 'case-posted', groupId: 'g1', caseId: 'n1' });
    handleLiveEvent({ type: 'case-posted', groupId: 'g1', caseId: 'n2' });
    handleLiveEvent({ type: 'case-posted', groupId: 'g1', caseId: 'c1' });
    await flush();

    expect(line(root)?.textContent?.trim()).toBe('2 new cases, reload');
    expect(rows(root)).toEqual(['c1', 'c2']);
    expect(root.querySelector('.newline')?.getAttribute('aria-live')).toBe('polite');
    expect(line(root)?.tagName).toBe('BUTTON');
    expect(getCases).toHaveBeenCalledTimes(1);
  });

  it('casePosted_ForAnotherGroup_OrOnlyAComment_NoLine', async () => {
    const root = mountList({ kind: 'group', groupId: 'g1' });
    await flush();

    handleLiveEvent({ type: 'case-posted', groupId: 'g2', caseId: 'n1' });
    handleLiveEvent({ type: 'comment-posted', groupId: 'g1', caseId: 'n2' });
    await flush();

    expect(line(root)).toBeNull();
  });

  it('reload_ClearsTheLine_AndTheListIsFetchedAgain', async () => {
    const root = mountList({ kind: 'group', groupId: 'g1' });
    await flush();
    handleLiveEvent({ type: 'case-posted', groupId: 'g1', caseId: 'n1' });
    await flush();
    getCases.mockResolvedValue(page(['n1', 'c1', 'c2']));

    (line(root) as HTMLButtonElement).click();
    await flush();

    expect(getCases).toHaveBeenCalledTimes(2);
    expect(rows(root)).toEqual(['n1', 'c1', 'c2']);
    expect(line(root)).toBeNull();
    expect(currentPostedSeq()).toBeGreaterThan(0);
    expect(postedCases.value.map((p) => p.caseId)).toEqual(['n1']);
  });

  it('newCasesList_AnyGroup_ShowsTheLine', async () => {
    const root = mountList({ kind: 'newCases' });
    await flush();

    handleLiveEvent({ type: 'case-posted', groupId: 'g7', caseId: 'n1' });
    await flush();

    expect(line(root)?.textContent?.trim()).toBe('1 new case, reload');
  });
});
