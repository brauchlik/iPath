// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter } from 'vue-router';
import en from '../../src/locales/en.json';

// WIZ4b (R25a): a draft in "My drafts" opens the case's edit page (the case page with ?edit=1), not the wizard; an unpublished case opens its case page.
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getMyHiddenCases: () => Promise.resolve({
    ok: true, status: 200,
    data: [
      { id: 'draft-1', state: 'Draft', title: 'A draft', groupName: 'Sample group', enteredOn: '2026-12-04T10:00:00Z' },
      { id: 'unpub-1', state: 'Unpublished', title: 'An unpublished case', groupName: 'Sample group', enteredOn: '2026-12-03T10:00:00Z' },
    ],
  }),
}));
vi.mock('../../src/content/useGroups', () => ({ useGroups: () => ({ refreshCounts: () => Promise.resolve() }) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ refresh: () => Promise.resolve() }) }));
vi.mock('../../src/components/AppShell.vue', () => ({ default: { setup: (_props: unknown, { slots }: { slots: { default?: () => unknown } }) => () => h('div', slots.default?.() as never) } }));

const { default: MyDraftsPage } = await import('../../src/pages/MyDraftsPage.vue');
const { default: CaseListRow } = await import('../../src/components/CaseListRow.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

async function mountView(render: () => ReturnType<typeof h>) {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/', component: { render: () => h('p') } }] });
  await router.push('/');
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } });
  const app = createApp({ render });
  app.use(i18n).use(router).mount(root);
  mounted.push({ app, root });
  for (let i = 0; i < 4; i++) await nextTick();
  await new Promise((resolve) => setTimeout(resolve, 0));
  await nextTick();
  return root;
}

describe('My drafts', () => {
  it('draftOpensTheEditPage_UnpublishedOpensTheCasePage', async () => {
    const root = await mountView(() => h(MyDraftsPage));

    const hrefs = Array.from(root.querySelectorAll('[data-testid="drafts-list"] a')).map((a) => a.getAttribute('href'));
    expect(hrefs).toEqual(['/cases/draft-1?edit=1', '/cases/unpub-1']);
  });
});

describe('the group case list', () => {
  it('draftRowOpensTheEditPage_PublishedRowTheCasePage', async () => {
    const item = (id: string, state: string) => ({ id, state, title: id, enteredOn: '2026-12-04T10:00:00Z', owner: { userId: 'u', displayName: 'Owner', city: null }, isNew: false });
    const columns = { accession: false, bodySite: false, type: false, detail: false };
    const root = await mountView(() => h('ul', [h(CaseListRow, { item: item('d1', 'Draft') as never, columns, showGroup: false, highlight: false }), h(CaseListRow, { item: item('p1', 'Published') as never, columns, showGroup: false, highlight: false })]));

    const hrefs = Array.from(root.querySelectorAll('a')).map((a) => a.getAttribute('href')).filter((href) => href?.startsWith('/cases/'));
    expect(hrefs).toEqual(['/cases/d1?edit=1', '/cases/p1']);
  });
});
