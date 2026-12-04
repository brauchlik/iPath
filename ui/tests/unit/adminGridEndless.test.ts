// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file, vue/require-prop-types */
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App, type Component } from 'vue';
import { createI18n } from 'vue-i18n';
import PrimeVue from 'primevue/config';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import { appendUnique, createLoadSequence, hasMoreRows } from '../../src/admin/endlessRows';

// MOBILE-UI3: the admin grids scroll on instead of paging on a phone. The rules (append, no duplicates, stale answers dropped) and the grid
// that uses them: the next page is asked for when the end of the list comes into view; a new sort, search or chip starts again at page 1.
const push = vi.fn();
vi.mock('vue-router', () => ({
  useRoute: () => ({ path: '/admin/users', fullPath: '/admin/users', query: {} }),
  useRouter: () => ({ push, replace: vi.fn() }),
}));
const Grid = (await import('../../src/admin/AdminGrid.vue')).default as unknown as Component;

describe('endless rows', () => {
  it('appendUnique_NewRowsGoAtTheEnd_InTheirOrder', () => {
    expect(appendUnique([{ id: 'a' }, { id: 'b' }], [{ id: 'c' }, { id: 'd' }]).map((r) => r.id)).toEqual(['a', 'b', 'c', 'd']);
  });

  it('appendUnique_ARowThatIsShownAlready_IsNotAddedAgain', () => {
    const have = [{ id: 'a' }, { id: 'b' }];
    expect(appendUnique(have, [{ id: 'b' }, { id: 'c' }, { id: 'c' }]).map((r) => r.id)).toEqual(['a', 'b', 'c']);
  });

  it('appendUnique_NothingNew_ReturnsTheSameArray', () => {
    const have = [{ id: 'a' }];
    expect(appendUnique(have, [{ id: 'a' }])).toBe(have);
    expect(appendUnique(have, [])).toBe(have);
  });

  it('hasMoreRows_OnlyWhileFewerAreShownThanCounted', () => {
    expect(hasMoreRows(25, 60)).toBe(true);
    expect(hasMoreRows(60, 60)).toBe(false);
    expect(hasMoreRows(0, 0)).toBe(false);
  });

  it('loadSequence_AnAnswerCountsOnlyUntilALaterLoadStarts', () => {
    const sequence = createLoadSequence();
    const first = sequence.start();
    expect(sequence.isCurrent(first)).toBe(true);
    const second = sequence.start();
    expect(sequence.isCurrent(first)).toBe(false);
    expect(sequence.isCurrent(second)).toBe(true);
    sequence.cancelAll();
    expect(sequence.isCurrent(second)).toBe(false);
  });
});

describe('AdminGrid on a phone', () => {
  const mounted: { app: App; root: HTMLElement }[] = [];
  const observers: { callback: IntersectionObserverCallback; target: Element | null; disconnected: boolean }[] = [];
  const columns = [{ key: 'name', label: 'Name', sortable: true }];

  const flush = async () => {
    for (let i = 0; i < 6; i++) await nextTick();
    await new Promise((resolve) => setTimeout(resolve, 0));
    for (let i = 0; i < 6; i++) await nextTick();
  };

  // The server's list: 7 rows, so 3 pages of 3 (the last one with one row).
  const everyone = Array.from({ length: 7 }, (_, i) => ({ id: `u${i + 1}`, name: `User ${i + 1}` }));
  const pageOf = (page: number, pageSize: number, rows = everyone) => ({ ok: true as const, items: rows.slice((page - 1) * pageSize, page * pageSize), total: rows.length });

  function mount(props: Record<string, unknown>, ref?: (instance: unknown) => void): HTMLElement {
    const root = document.createElement('div');
    document.body.append(root);
    const app = createApp({ render: () => h(Grid, { ...props, ref }) });
    app.component('RouterLink', { props: ['to'], setup: (_p: unknown, { slots }: { slots: { default?: () => unknown } }) => () => h('a', {}, slots.default?.() as never) });
    app.use(PrimeVue, { unstyled: true }).use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).mount(root);
    mounted.push({ app, root });
    return root;
  }

  // The end of the list comes into view: the observer that watches the sentinel fires (a new observer is made after every answer).
  async function endInView() {
    const live = observers.filter((o) => !o.disconnected && o.target);
    expect(live.length).toBeGreaterThan(0);
    for (const o of live) o.callback([{ isIntersecting: true, target: o.target } as IntersectionObserverEntry], {} as IntersectionObserver);
    await flush();
  }

  const names = (root: HTMLElement) => [...root.querySelectorAll('tbody tr td')].map((td) => td.textContent?.trim());
  const shown = (root: HTMLElement) => root.querySelector('[data-testid="t-shown"]')?.textContent?.trim();

  beforeEach(() => {
    push.mockReset();
    observers.length = 0;
    window.matchMedia = ((query: string) => ({ matches: true, media: query, addEventListener: vi.fn(), removeEventListener: vi.fn() })) as unknown as typeof window.matchMedia;
    class FakeObserver {
      private readonly entry: (typeof observers)[number];
      constructor(callback: IntersectionObserverCallback) {
        this.entry = { callback, target: null, disconnected: false };
        observers.push(this.entry);
      }
      observe(target: Element) { this.entry.target = target; }
      disconnect() { this.entry.disconnected = true; }
      unobserve() { /* not used */ }
    }
    vi.stubGlobal('IntersectionObserver', FakeObserver);
  });
  afterEach(() => {
    for (const { app, root } of mounted.splice(0)) {
      app.unmount();
      root.remove();
    }
    vi.unstubAllGlobals();
  });

  it('firstPage_ThenTheNextPagesAreAppended_AndNoPagerIsShown', async () => {
    const load = vi.fn((r: { page: number; pageSize: number }) => Promise.resolve(pageOf(r.page, r.pageSize)));
    const root = mount({ title: 'Users', columns, testid: 't', load, pageSizes: [3] });
    await flush();

    expect(names(root)).toEqual(['User 1', 'User 2', 'User 3']);
    expect(load).toHaveBeenLastCalledWith(expect.objectContaining({ page: 1 }));
    expect(root.querySelector('[data-testid="t-pager"]')).toBeNull();
    expect(root.querySelector('select')).toBeNull();
    expect(shown(root)).toBe('3 of 7');

    await endInView();
    expect(load).toHaveBeenLastCalledWith(expect.objectContaining({ page: 2 }));
    expect(names(root)).toEqual(['User 1', 'User 2', 'User 3', 'User 4', 'User 5', 'User 6']);
    await endInView();
    expect(load).toHaveBeenLastCalledWith(expect.objectContaining({ page: 3 }));
    expect(names(root)).toHaveLength(7);
    expect(shown(root)).toBe('7 of 7');
    // Everything is shown: the end of the list asks for nothing more.
    const calls = load.mock.calls.length;
    await endInView();
    expect(load).toHaveBeenCalledTimes(calls);
  });

  it('theEndSeenTwiceWhileARequestIsOnItsWay_AsksOnce_AndShowsNoRowTwice', async () => {
    let release!: () => void;
    const gate = new Promise<void>((resolve) => { release = resolve; });
    const load = vi.fn(async (r: { page: number; pageSize: number }) => {
      if (r.page === 2) await gate;
      return pageOf(r.page, r.pageSize);
    });
    const root = mount({ title: 'Users', columns, testid: 't', load, pageSizes: [3] });
    await flush();

    await endInView();
    await endInView();
    expect(load.mock.calls.filter(([r]) => r.page === 2)).toHaveLength(1);
    release();
    await flush();
    expect(names(root)).toEqual(['User 1', 'User 2', 'User 3', 'User 4', 'User 5', 'User 6']);
  });

  it('aRowThatMovedToTheNextPageMeanwhile_IsShownOnce', async () => {
    // Between page 1 and page 2 a row of page 1 moved to page 2: page 2 starts with a row that is shown already.
    const load = vi.fn((r: { page: number }) => Promise.resolve(r.page === 1
      ? { ok: true as const, items: [{ id: 'a', name: 'A' }, { id: 'b', name: 'B' }], total: 4 }
      : { ok: true as const, items: [{ id: 'b', name: 'B' }, { id: 'c', name: 'C' }], total: 4 }));
    const root = mount({ title: 'Users', columns, testid: 't', load, pageSizes: [2] });
    await flush();
    await endInView();
    expect(names(root)).toEqual(['A', 'B', 'C']);
  });

  it('aNewSort_StartsAgainAtPageOne_AndDropsTheAppendedRows', async () => {
    const load = vi.fn((r: { page: number; pageSize: number; desc: boolean }) => Promise.resolve(pageOf(r.page, r.pageSize, r.desc ? [...everyone].reverse() : everyone)));
    let handle: { state: { page: number }; reload: () => Promise<void> } | null = null;
    const root = mount({ title: 'Users', columns, testid: 't', load, pageSizes: [3], defaultSort: 'name' }, (instance) => { handle = instance as typeof handle; });
    await flush();
    await endInView();
    expect(names(root)).toHaveLength(6);

    // The header of the sorted column: ascending becomes descending.
    (root.querySelector('thead th') as HTMLElement).click();
    await flush();
    expect(load).toHaveBeenLastCalledWith(expect.objectContaining({ page: 1, desc: true }));
    expect(names(root)).toEqual(['User 7', 'User 6', 'User 5']);
    expect(handle!.state.page).toBe(1);
  });

  it('aNewSearch_StartsAgainAtPageOne', async () => {
    const load = vi.fn((r: { page: number; pageSize: number; search: string }) => Promise.resolve(pageOf(r.page, r.pageSize, r.search ? everyone.filter((u) => u.name.endsWith('3')) : everyone)));
    const root = mount({ title: 'Users', columns, testid: 't', load, pageSizes: [3] });
    await flush();
    await endInView();
    expect(names(root)).toHaveLength(6);

    const input = root.querySelector('input[type="search"]') as HTMLInputElement;
    input.value = '3';
    input.dispatchEvent(new Event('input'));
    await new Promise((resolve) => setTimeout(resolve, 400));
    await flush();
    expect(load).toHaveBeenLastCalledWith(expect.objectContaining({ page: 1, search: '3' }));
    expect(names(root)).toEqual(['User 3']);
  });

  it('anAnswerForTheOldList_ThatArrivesAfterANewSearch_IsDropped', async () => {
    let release!: () => void;
    const gate = new Promise<void>((resolve) => { release = resolve; });
    const load = vi.fn(async (r: { page: number; pageSize: number; search: string }) => {
      if (r.page === 2) await gate;
      return pageOf(r.page, r.pageSize, r.search ? [{ id: 'x', name: 'Found' }] : everyone);
    });
    const root = mount({ title: 'Users', columns, testid: 't', load, pageSizes: [3] });
    await flush();
    await endInView();
    const input = root.querySelector('input[type="search"]') as HTMLInputElement;
    input.value = 'f';
    input.dispatchEvent(new Event('input'));
    await new Promise((resolve) => setTimeout(resolve, 400));
    await flush();
    expect(names(root)).toEqual(['Found']);
    release();
    await flush();
    // The page 2 of the old list came late: nothing of it is in the new list.
    expect(names(root)).toEqual(['Found']);
  });

  it('aFailedNextPage_KeepsTheRows_ShowsTheErrorNote_AndRetryAsksAgain', async () => {
    let fail = true;
    const load = vi.fn((r: { page: number; pageSize: number }) => Promise.resolve(r.page === 2 && fail ? { ok: false as const } : pageOf(r.page, r.pageSize)));
    const root = mount({ title: 'Users', columns, testid: 't', load, pageSizes: [3] });
    await flush();
    await endInView();

    expect(names(root)).toEqual(['User 1', 'User 2', 'User 3']);
    expect(root.querySelector('[role="alert"]')).not.toBeNull();
    const retry = root.querySelector('[data-testid="t-retry"]') as HTMLElement;
    expect(retry).not.toBeNull();
    fail = false;
    retry.click();
    await flush();
    expect(names(root)).toHaveLength(6);
    expect(root.querySelector('[role="alert"]')).toBeNull();
  });

  it('aFailedFirstPage_ShowsTheErrorNoteWithRetry', async () => {
    let fail = true;
    const load = vi.fn((r: { page: number; pageSize: number }) => Promise.resolve(fail ? { ok: false as const } : pageOf(r.page, r.pageSize)));
    const root = mount({ title: 'Users', columns, testid: 't', load, pageSizes: [3] });
    await flush();
    expect(root.querySelector('[role="alert"]')).not.toBeNull();
    fail = false;
    (root.querySelector('[data-testid="t-retry"]') as HTMLElement).click();
    await flush();
    expect(names(root)).toEqual(['User 1', 'User 2', 'User 3']);
  });

  it('theObserver_IsDisconnectedWhenTheGridGoes', async () => {
    const load = vi.fn((r: { page: number; pageSize: number }) => Promise.resolve(pageOf(r.page, r.pageSize)));
    mount({ title: 'Users', columns, testid: 't', load, pageSizes: [3] });
    await flush();
    expect(observers.some((o) => !o.disconnected)).toBe(true);
    for (const { app, root } of mounted.splice(0)) {
      app.unmount();
      root.remove();
    }
    expect(observers.every((o) => o.disconnected)).toBe(true);
  });

  it('endlessOff_KeepsThePagerOnAPhone', async () => {
    const load = vi.fn((r: { page: number; pageSize: number }) => Promise.resolve(pageOf(r.page, r.pageSize)));
    const root = mount({ title: 'Members', columns, testid: 't', load, pageSizes: [3], endless: false });
    await flush();
    expect(root.querySelector('[data-testid="t-pager"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="t-more"]')).toBeNull();
  });
});

describe('AdminGrid on a desktop', () => {
  it('keepsThePager_AndNeverAsksForMoreByScrolling', async () => {
    window.matchMedia = ((query: string) => ({ matches: false, media: query, addEventListener: vi.fn(), removeEventListener: vi.fn() })) as unknown as typeof window.matchMedia;
    const root = document.createElement('div');
    document.body.append(root);
    const load = vi.fn((r: { page: number; pageSize: number }) => Promise.resolve({ ok: true as const, items: [{ id: 'a', name: 'A' }], total: 40 + r.page * 0 }));
    const app = createApp({ render: () => h(Grid, { title: 'Users', columns: [{ key: 'name', label: 'Name' }], testid: 't', load, pageSizes: [25] }) });
    app.component('RouterLink', { props: ['to'], setup: (_p: unknown, { slots }: { slots: { default?: () => unknown } }) => () => h('a', {}, slots.default?.() as never) });
    app.use(PrimeVue, { unstyled: true }).use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).mount(root);
    for (let i = 0; i < 12; i++) await nextTick();
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(root.querySelector('[data-testid="t-pager"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="t-more"]')).toBeNull();
    expect(load).toHaveBeenCalledTimes(1);
    app.unmount();
    root.remove();
  });
});
