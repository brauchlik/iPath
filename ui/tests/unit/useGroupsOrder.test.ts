import { afterEach, describe, expect, it, vi } from 'vitest';

// LIVE2 (M2): the group list is fetched from several places (load, the live events, the page that opens, the app's follow-up). Answers can come
// back out of order; an older one must never replace a newer one.
const getMyGroups = vi.fn();
const getMyCounts = vi.fn();
const getMyHiddenCases = vi.fn();
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getGroupCounts: vi.fn(),
  getMyGroups: (...args: unknown[]) => getMyGroups(...args) as unknown,
  getMyCounts: (...args: unknown[]) => getMyCounts(...args) as unknown,
  getMyHiddenCases: (...args: unknown[]) => getMyHiddenCases(...args) as unknown,
}));

const { useGroups } = await import('../../src/content/useGroups');

const group = (id: string) => ({ id, name: `Group ${id}`, communityId: 'k', communityName: 'K', communitySlug: 'k', membershipMode: 'Inherit', access: {}, unreadCount: 0, totalCount: 1 });
const ok = <T>(data: T) => ({ ok: true as const, status: 200, data });
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((r) => (resolve = r));
  return { promise, resolve };
}

afterEach(() => {
  useGroups().forget();
  vi.resetAllMocks();
});

describe('useGroups: answers out of order', () => {
  async function loaded() {
    getMyGroups.mockResolvedValue(ok([group('a')]));
    getMyHiddenCases.mockResolvedValue(ok([]));
    getMyCounts.mockResolvedValue(ok({ newCases: 0, newComments: 0 }));
    const store = useGroups();
    await store.ensure('acc-1', { reload: true });
    return store;
  }

  it('refreshCounts_twoOverlapping_theOlderAnswerArrivingLastDoesNotOverwriteTheNewer', async () => {
    const store = await loaded();
    const first = { groups: deferred<unknown>(), counts: deferred<unknown>() };
    const second = { groups: deferred<unknown>(), counts: deferred<unknown>() };
    getMyGroups.mockReturnValueOnce(first.groups.promise).mockReturnValueOnce(second.groups.promise);
    getMyCounts.mockReturnValueOnce(first.counts.promise).mockReturnValueOnce(second.counts.promise);
    getMyHiddenCases.mockResolvedValue(ok([]));

    const older = store.refreshCounts();
    const newer = store.refreshCounts();
    second.groups.resolve(ok([group('a'), group('b')]));
    second.counts.resolve(ok({ newCases: 2, newComments: 0 }));
    await newer;
    first.groups.resolve(ok([group('a')]));
    first.counts.resolve(ok({ newCases: 9, newComments: 9 }));
    await older;

    expect(store.groups.value?.map((g) => g.id)).toEqual(['a', 'b']);
    expect(store.counts.value).toEqual({ newCases: 2, newComments: 0 });
  });

  it('refreshCounts_inOrder_theNewerAnswerIsTheLastOne', async () => {
    const store = await loaded();
    getMyGroups.mockResolvedValueOnce(ok([group('a'), group('b')])).mockResolvedValueOnce(ok([group('c')]));
    getMyCounts.mockResolvedValue(ok({ newCases: 1, newComments: 1 }));
    getMyHiddenCases.mockResolvedValue(ok([]));
    await store.refreshCounts();
    await store.refreshCounts();
    expect(store.groups.value?.map((g) => g.id)).toEqual(['c']);
  });

  it('ensureReload_aRefreshStartedAfterItAnsweredFirst_isNotOverwrittenByTheLoad', async () => {
    const store = await loaded();
    const load = { groups: deferred<unknown>() };
    getMyGroups.mockReturnValueOnce(load.groups.promise);
    getMyHiddenCases.mockResolvedValue(ok([]));
    getMyCounts.mockResolvedValue(ok({ newCases: 0, newComments: 0 }));
    const reloading = store.ensure('acc-1', { reload: true });

    getMyGroups.mockResolvedValueOnce(ok([group('a'), group('b')]));
    await store.refreshCounts();
    load.groups.resolve(ok([group('a')]));
    await reloading;

    expect(store.groups.value?.map((g) => g.id)).toEqual(['a', 'b']);
  });
});
