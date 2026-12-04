// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  openLiveStream, openSharedLiveStream, streamPath, type ChannelLike, type EventSourceLike, type TabEnvironment,
} from '../../src/notifications/liveStream';

const getMe = vi.fn();
const logout = vi.fn();
vi.mock('../../src/api/account', () => ({
  getMe: (...args: unknown[]) => getMe(...args) as unknown,
  logout: (...args: unknown[]) => logout(...args) as unknown,
}));

const { useSession, setReprobeDelay } = await import('../../src/session/useSession');
const drafts = await import('../../src/content/commentDrafts');

class FakeSource implements EventSourceLike {
  listeners = new Map<string, ((event: MessageEvent<string>) => void)[]>();
  closed = false;

  addEventListener(type: string, listener: (event: MessageEvent<string>) => void) {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
  }

  close() {
    this.closed = true;
  }

  emit(type: string, data: string) {
    for (const listener of this.listeners.get(type) ?? []) listener(new MessageEvent(type, { data }));
  }
}

const me = (id: string) => ({ ok: true, status: 200, data: { account: { id, userName: id, email: '', roles: [], hasPassword: true, externalLogins: [], termsRequired: false }, profile: {} } });

describe('openLiveStream', () => {
  it('countsAndRows_HandedOn_TheOwnStreamPath', () => {
    const source = new FakeSource();
    const urls: string[] = [];
    const count = vi.fn();
    const notification = vi.fn();
    openLiveStream({ count, notification }, (url) => {
      urls.push(url);
      return source;
    });

    source.emit('count', '{"total":3,"messages":1,"cases":2}');
    source.emit('notification', '{"id":"n1","kind":"Message"}');
    source.emit('notification', 'not json');

    expect(urls).toEqual([streamPath]);
    expect(count).toHaveBeenCalledWith({ total: 3, messages: 1, cases: 2 });
    expect(notification).toHaveBeenCalledTimes(1);
    expect(notification).toHaveBeenCalledWith({ id: 'n1', kind: 'Message' });
  });

  it('replaced_ClosesTheSource_NothingMoreHandedOn', () => {
    const source = new FakeSource();
    const count = vi.fn();
    openLiveStream({ count, notification: vi.fn() }, () => source);

    source.emit('replaced', '{}');
    source.emit('count', '{"total":1,"messages":1,"cases":0}');

    expect(source.closed).toBe(true);
    expect(count).not.toHaveBeenCalled();
  });

  it('noEventSourceInTheBrowser_PollOnly', () => {
    const close = openLiveStream({ count: vi.fn(), notification: vi.fn() }, () => null);
    expect(() => close()).not.toThrow();
  });
});

// S5 (fix round): the tabs of one browser share one stream. A fake Web Lock (one holder at a time, the next waiter gets it on release)
// and a fake BroadcastChannel (delivers to every other member of the same name).
function browser() {
  const holders = new Map<string, { queue: { held: () => Promise<void>; signal: AbortSignal }[]; busy: boolean }>();
  const members = new Map<string, Set<(message: unknown) => void>>();
  async function next(name: string) {
    const lock = holders.get(name)!;
    if (lock.busy) return;
    const waiter = lock.queue.shift();
    if (!waiter) return;
    if (waiter.signal.aborted) return next(name);
    lock.busy = true;
    await waiter.held();
    lock.busy = false;
    await next(name);
  }

  const tab = (): TabEnvironment => ({
    lock: (name, signal, held) => {
      const lock = holders.get(name) ?? { queue: [], busy: false };
      holders.set(name, lock);
      lock.queue.push({ held, signal });
      void next(name);
      return Promise.resolve();
    },
    channel: (name): ChannelLike => {
      const set = members.get(name) ?? new Set();
      members.set(name, set);
      let mine: ((message: unknown) => void) | null = null;
      return {
        postMessage: (message) => {
          for (const member of set) if (member !== mine) member(message);
        },
        addEventListener: (_type, listener) => {
          mine = (message) => listener(new MessageEvent('message', { data: message }));
          set.add(mine);
        },
        close: () => {
          if (mine) set.delete(mine);
        },
      };
    },
  });
  return { tab };
}

const settle = async () => {
  for (let i = 0; i < 10; i++) await Promise.resolve();
};

describe('openSharedLiveStream', () => {
  it('twoTabs_OneStream_TheOtherTabGetsTheEventsRelayed', async () => {
    const b = browser();
    const sources: FakeSource[] = [];
    const create = () => {
      const source = new FakeSource();
      sources.push(source);
      return source;
    };
    const first = { count: vi.fn(), notification: vi.fn() };
    const second = { count: vi.fn(), notification: vi.fn() };
    openSharedLiveStream('acc', first, create, b.tab());
    openSharedLiveStream('acc', second, create, b.tab());
    await settle();

    sources[0]!.emit('count', '{"total":2,"messages":1,"cases":1}');
    sources[0]!.emit('notification', '{"id":"n9","kind":"CaseNew"}');

    expect(sources).toHaveLength(1);
    expect(first.count).toHaveBeenCalledWith({ total: 2, messages: 1, cases: 1 });
    expect(second.count).toHaveBeenCalledWith({ total: 2, messages: 1, cases: 1 });
    expect(second.notification).toHaveBeenCalledWith({ id: 'n9', kind: 'CaseNew' });
  });

  it('theHoldingTabCloses_TheNextTabOpensTheStream', async () => {
    const b = browser();
    const sources: FakeSource[] = [];
    const create = () => {
      const source = new FakeSource();
      sources.push(source);
      return source;
    };
    const closeFirst = openSharedLiveStream('acc2', { count: vi.fn(), notification: vi.fn() }, create, b.tab());
    const second = { count: vi.fn(), notification: vi.fn() };
    openSharedLiveStream('acc2', second, create, b.tab());
    await settle();

    closeFirst();
    await settle();

    expect(sources).toHaveLength(2);
    expect(sources[0]!.closed).toBe(true);
    sources[1]!.emit('count', '{"total":5,"messages":5,"cases":0}');
    expect(second.count).toHaveBeenCalledWith({ total: 5, messages: 5, cases: 0 });
  });

  it('anotherAccount_ItsOwnStream', async () => {
    const b = browser();
    let opened = 0;
    const create = () => {
      opened += 1;
      return new FakeSource();
    };
    openSharedLiveStream('acc3', { count: vi.fn(), notification: vi.fn() }, create, b.tab());
    openSharedLiveStream('acc4', { count: vi.fn(), notification: vi.fn() }, create, b.tab());
    await settle();

    expect(opened).toBe(2);
  });

  it('noLocksOrChannelInTheBrowser_EveryTabItsOwnStream', () => {
    let opened = 0;
    const create = () => {
      opened += 1;
      return new FakeSource();
    };
    openSharedLiveStream('acc5', { count: vi.fn(), notification: vi.fn() }, create, { lock: null, channel: null });
    openSharedLiveStream('acc5', { count: vi.fn(), notification: vi.fn() }, create, { lock: null, channel: null });

    expect(opened).toBe(2);
  });
});

describe('session and drafts (rule D4)', () => {
  beforeEach(() => {
    localStorage.clear();
    setReprobeDelay(0);
  });

  afterEach(() => {
    vi.clearAllMocks();
    localStorage.clear();
  });

  async function signedInWithADraft() {
    getMe.mockResolvedValueOnce(me('user-s'));
    await useSession().refresh();
    drafts.setDraft(drafts.draftKey('case-s', null), 'typed');
    expect(Object.keys(localStorage).some((k) => k.startsWith('ipath.draft.user-s.'))).toBe(true);
  }

  it('signOut_DeletesEveryDraftInTheBrowser', async () => {
    await signedInWithADraft();
    logout.mockResolvedValueOnce({ ok: true, status: 204, data: undefined });

    await useSession().signOut();

    expect(Object.keys(localStorage).filter((k) => k.startsWith('ipath.draft.'))).toEqual([]);
    expect(drafts.getDraft(drafts.draftKey('case-s', null))).toBe('');
  });

  it('sessionEnded_401_DeletesThem', async () => {
    await signedInWithADraft();
    getMe.mockResolvedValueOnce({ ok: false, status: 401, code: null, errors: {} });
    getMe.mockResolvedValueOnce({ ok: false, status: 401, code: null, errors: {} });

    await useSession().refresh();

    expect(getMe).toHaveBeenCalledTimes(3);
    expect(useSession().me.value).toBeNull();
    expect(Object.keys(localStorage).filter((k) => k.startsWith('ipath.draft.'))).toEqual([]);
  });

  it('oneStale401ThenMeOk_StaysSignedInAndKeepsDrafts', async () => {
    await signedInWithADraft();
    getMe.mockResolvedValueOnce({ ok: false, status: 401, code: null, errors: {} });
    getMe.mockResolvedValueOnce(me('user-s'));

    await useSession().refresh();

    expect(getMe).toHaveBeenCalledTimes(3);
    expect(useSession().me.value?.account.id).toBe('user-s');
    expect(drafts.getDraft(drafts.draftKey('case-s', null))).toBe('typed');
  });

  it('networkFailure_KeepsThemForTheNextSignedInRead', async () => {
    await signedInWithADraft();
    getMe.mockResolvedValueOnce({ ok: false, status: 0, code: null, errors: {} });

    await useSession().refresh();
    getMe.mockResolvedValueOnce(me('user-s'));
    await useSession().refresh();

    expect(drafts.getDraft(drafts.draftKey('case-s', null))).toBe('typed');
  });
});
