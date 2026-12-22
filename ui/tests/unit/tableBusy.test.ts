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
import TableBusy from '../../src/components/TableBusy.vue';

// R45: the one loading state of every table and list. A first load shows the thin line and the placeholder rows, never an empty state;
// a reload keeps the rows and shows only the line; an answer clears it all; an error is not shown as loading.
const getCases = vi.fn();
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }), getCases: (...args: unknown[]) => getCases(...args) as unknown }));
vi.mock('vue-router', () => ({
  useRoute: () => ({ path: '/groups/g1', fullPath: '/groups/g1', query: {} }),
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() }),
}));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ refresh: vi.fn() }) }));
const { default: AdminGrid } = await import('../../src/admin/AdminGrid.vue');
const { default: CaseList } = await import('../../src/components/CaseList.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 8; i++) await nextTick();
  await new Promise((resolve) => setTimeout(resolve, 0));
  for (let i = 0; i < 8; i++) await nextTick();
};

function mount(component: Component, props: Record<string, unknown>, ref?: (instance: unknown) => void): HTMLElement {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(component, { ...props, ref }) });
  app.component('RouterLink', { props: ['to'], setup: (_props: unknown, { slots }: { slots: { default?: () => unknown } }) => () => h('a', {}, slots.default?.() as never) });
  app.use(PrimeVue, { unstyled: true }).use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).mount(root);
  mounted.push({ app, root });
  return root;
}

beforeEach(() => {
  window.matchMedia = ((query: string) => ({ matches: false, media: query, addEventListener: vi.fn(), removeEventListener: vi.fn() })) as unknown as typeof window.matchMedia;
  getCases.mockReset();
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((r) => { resolve = r; });
  return { promise, resolve };
}

const q = (root: HTMLElement, selector: string) => root.querySelector(selector);
const qa = (root: HTMLElement, selector: string) => [...root.querySelectorAll(selector)];

describe('TableBusy', () => {
  it('loadingWithSkeleton_DrawsTheLineTheRowsAndTheHiddenStatus', () => {
    const root = mount(TableBusy, { loading: true, skeleton: true, rows: 5, cells: 4 });
    expect(q(root, '[data-testid="busy-line"]')).not.toBeNull();
    expect(qa(root, '[data-skeleton-row]')).toHaveLength(5);
    expect(qa(root, '[data-skeleton-row]')[0]?.querySelectorAll('.sk')).toHaveLength(4);
    expect(q(root, '[role="status"]')?.textContent).toBe('Loading…');
    expect(q(root, '[role="status"]')?.getAttribute('aria-live')).toBe('polite');
  });

  it('loadingWithoutSkeleton_DrawsOnlyTheLine', () => {
    const root = mount(TableBusy, { loading: true });
    expect(q(root, '[data-testid="busy-line"]')).not.toBeNull();
    expect(q(root, '[data-testid="busy-skeleton"]')).toBeNull();
  });

  it('notLoading_DrawsNothing_AndTheStatusIsEmpty', () => {
    const root = mount(TableBusy, { loading: false, skeleton: true });
    expect(q(root, '[data-testid="busy-line"]')).toBeNull();
    expect(q(root, '[data-testid="busy-skeleton"]')).toBeNull();
    expect(q(root, '[role="status"]')?.textContent).toBe('');
  });
});

describe('AdminGrid loading state', () => {
  const columns = [{ key: 'name', label: 'Name' }, { key: 'email', label: 'Email' }];
  const grid = (root: HTMLElement) => q(root, '[data-testid="t-grid"]')!;
  const rowsOf = [{ id: 'a', name: 'Ada', email: 'ada@example.org' }, { id: 'b', name: 'Grace', email: 'grace@example.org' }];

  it('firstLoad_ShowsLineAndSkeletonRows_NoEmptyState_AriaBusy', async () => {
    const answer = deferred<{ ok: true; items: typeof rowsOf; total: number }>();
    const root = mount(AdminGrid, { title: 'Users', columns, testid: 't', load: () => answer.promise });
    await flush();

    expect(grid(root).getAttribute('aria-busy')).toBe('true');
    expect(q(root, '[data-testid="t-busy-line"]')).not.toBeNull();
    expect(qa(root, '[data-testid="t-busy-skeleton"] [data-skeleton-row]').length).toBeGreaterThanOrEqual(5);
    expect(q(root, '[data-testid="t-empty"]')).toBeNull();
    expect(q(root, '[role="status"]')?.textContent).toBe('Loading…');
  });

  it('answerWithRows_ClearsTheLineAndTheSkeleton', async () => {
    const root = mount(AdminGrid, { title: 'Users', columns, testid: 't', load: () => Promise.resolve({ ok: true as const, items: rowsOf, total: 2 }) });
    await flush();

    expect(grid(root).getAttribute('aria-busy')).toBe('false');
    expect(q(root, '[data-testid="t-busy-line"]')).toBeNull();
    expect(q(root, '[data-testid="t-busy-skeleton"]')).toBeNull();
    expect(root.textContent).toContain('Grace');
  });

  it('reload_KeepsTheRows_ShowsOnlyTheLine', async () => {
    const second = deferred<{ ok: true; items: typeof rowsOf; total: number }>();
    let calls = 0;
    let handle: { reload: () => Promise<void> } | null = null;
    const root = mount(AdminGrid, {
      title: 'Users', columns, testid: 't',
      load: () => (++calls === 1 ? Promise.resolve({ ok: true as const, items: rowsOf, total: 2 }) : second.promise),
    }, (instance) => { handle = instance as typeof handle; });
    await flush();

    void handle!.reload();
    await flush();

    expect(grid(root).getAttribute('aria-busy')).toBe('true');
    expect(q(root, '[data-testid="t-busy-line"]')).not.toBeNull();
    expect(q(root, '[data-testid="t-busy-skeleton"]')).toBeNull();
    expect(root.textContent).toContain('Grace');
    expect(q(root, '[data-testid="t-empty"]')).toBeNull();

    second.resolve({ ok: true, items: rowsOf, total: 2 });
    await flush();
    expect(q(root, '[data-testid="t-busy-line"]')).toBeNull();
  });

  it('emptyAnswer_ShowsTheEmptyState_NotTheSkeleton', async () => {
    const root = mount(AdminGrid, { title: 'Users', columns, testid: 't', load: () => Promise.resolve({ ok: true as const, items: [], total: 0 }) });
    await flush();

    expect(q(root, '[data-testid="t-empty"]')).not.toBeNull();
    expect(q(root, '[data-testid="t-busy-line"]')).toBeNull();
    expect(q(root, '[data-testid="t-busy-skeleton"]')).toBeNull();
    expect(grid(root).getAttribute('aria-busy')).toBe('false');
  });

  it('failure_ShowsTheError_NotLoading_NotEmpty', async () => {
    const root = mount(AdminGrid, { title: 'Users', columns, testid: 't', load: () => Promise.resolve({ ok: false as const }) });
    await flush();

    expect(q(root, '[role="alert"]')).not.toBeNull();
    expect(q(root, '[data-testid="t-busy-line"]')).toBeNull();
    expect(q(root, '[data-testid="t-busy-skeleton"]')).toBeNull();
    expect(q(root, '[data-testid="t-empty"]')).toBeNull();
    expect(grid(root).getAttribute('aria-busy')).toBe('false');
  });
});

describe('CaseList loading state', () => {
  const caseRow = (id: string) => ({ id, title: `Case ${id}`, state: 'Published', isNew: false, newComments: 0, owner: { userId: 'o', userName: 'Owner', city: null }, enteredOn: '2026-11-01T00:00:00Z', canOpen: true });
  const page = (ids: string[]) => ({ ok: true, status: 200, data: { items: ids.map(caseRow), page: 1, pageSize: 25, totalCount: ids.length, unreadCount: 0, nextCursor: null } });

  it('firstLoad_ShowsLineAndSkeletonRows_NoEmptyState_AriaBusy', async () => {
    getCases.mockReturnValue(new Promise(() => undefined));
    const root = mount(CaseList, { kind: 'group', groupId: 'g1' });
    await flush();

    expect(q(root, '[data-testid="case-list-loading"]')?.getAttribute('aria-busy')).toBe('true');
    expect(q(root, '[data-testid="case-busy-line"]')).not.toBeNull();
    expect(qa(root, '[data-skeleton-row]').length).toBeGreaterThanOrEqual(5);
    expect(q(root, '[data-testid="case-empty"]')).toBeNull();
    expect(q(root, '[data-testid="case-list"]')).toBeNull();
  });

  it('answer_ShowsTheRows_AndNothingOfTheLoadingState', async () => {
    getCases.mockResolvedValue(page(['c1', 'c2']));
    const root = mount(CaseList, { kind: 'group', groupId: 'g1' });
    await flush();

    expect(qa(root, '[data-case]')).toHaveLength(2);
    expect(q(root, '[data-testid="case-busy-line"]')).toBeNull();
    expect(q(root, '[data-skeleton-row]')).toBeNull();
    expect(q(root, '.rowlist')?.getAttribute('aria-busy')).toBe('false');
  });

  it('reload_KeepsTheRows_ShowsOnlyTheLine', async () => {
    const second = deferred<ReturnType<typeof page>>();
    getCases.mockResolvedValueOnce(page(['c1', 'c2'])).mockReturnValueOnce(second.promise);
    let handle: { reload: () => Promise<void> } | null = null;
    const root = mount(CaseList, { kind: 'group', groupId: 'g1' }, (instance) => { handle = instance as typeof handle; });
    await flush();

    void handle!.reload();
    await flush();

    expect(qa(root, '[data-case]')).toHaveLength(2);
    expect(q(root, '[data-testid="case-busy-line"]')).not.toBeNull();
    expect(q(root, '[data-skeleton-row]')).toBeNull();
    expect(q(root, '.rowlist')?.getAttribute('aria-busy')).toBe('true');

    second.resolve(page(['c1', 'c2', 'c3']));
    await flush();
    expect(qa(root, '[data-case]')).toHaveLength(3);
    expect(q(root, '[data-testid="case-busy-line"]')).toBeNull();
  });

  it('emptyAnswer_ShowsTheEmptyState', async () => {
    getCases.mockResolvedValue(page([]));
    const root = mount(CaseList, { kind: 'group', groupId: 'g1' });
    await flush();

    expect(q(root, '[data-testid="case-empty"]')).not.toBeNull();
    expect(q(root, '[data-skeleton-row]')).toBeNull();
    expect(q(root, '[data-testid="case-busy-line"]')).toBeNull();
  });

  it('failure_ShowsTheError_NotLoading', async () => {
    getCases.mockResolvedValue({ ok: false, status: 500, code: null, errors: {} });
    const root = mount(CaseList, { kind: 'group', groupId: 'g1' });
    await flush();

    expect(q(root, '[role="alert"]')).not.toBeNull();
    expect(q(root, '[data-skeleton-row]')).toBeNull();
    expect(q(root, '[data-testid="case-busy-line"]')).toBeNull();
    expect(q(root, '[data-testid="case-empty"]')).toBeNull();
  });
});
