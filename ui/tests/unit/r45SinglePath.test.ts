// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import type { ValueSetCode } from '../../src/api/valueSets';
import { forgetValueSets } from '../../src/content/valueSets';

// R45: a region with one single entry that has sub-sites opens that entry by itself. Made-up value set.
const searchValueSet = vi.fn();
vi.mock('../../src/api/valueSets', async (original) => ({
  ...(await original<typeof import('../../src/api/valueSets')>()),
  searchValueSet: (...args: unknown[]) => searchValueSet(...args) as unknown,
  valueSetTitles: () => Promise.resolve({ ok: true as const, status: 200, data: {} }),
}));

const { default: TopographyPicker } = await import('../../src/questionnaires/TopographyPicker.vue');
const ok = <T,>(data: T) => Promise.resolve({ ok: true as const, status: 200, data });
const code = (c: string, title: string, extra: Partial<ValueSetCode> = {}): ValueSetCode => ({ code: c, title, pickable: true, hasChildren: false, path: [], ...extra });

function answer(_set: string, _lang: string, query: { parent?: string }) {
  if (query.parent === 'REGION-B') return ok({ items: [code('X50', 'Gland X', { hasChildren: true })], total: 1 });
  if (query.parent === 'X50') return ok({ items: [code('X50.1', 'Upper part'), code('X50.2', 'Lower part')], total: 2 });
  if (query.parent === 'REGION-T') return ok({ items: [code('Y10', 'Organ Y1', { hasChildren: true }), code('Y20', 'Organ Y2', { hasChildren: true })], total: 2 });
  if (query.parent) return ok({ items: [], total: 0 });
  return ok({ items: [code('REGION-B', 'Region B', { pickable: false, hasChildren: true }), code('REGION-T', 'Region T', { pickable: false, hasChildren: true })], total: 2 });
}

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => { for (let i = 0; i < 12; i++) { await Promise.resolve(); await nextTick(); } };

beforeEach(() => {
  Object.defineProperty(window, 'matchMedia', { configurable: true, value: (q: string) => ({ matches: true, media: q, addEventListener: vi.fn(), removeEventListener: vi.fn() }) });
  searchValueSet.mockImplementation(answer);
});
afterEach(() => {
  mounted.splice(0).forEach(({ app, root }) => { app.unmount(); root.remove(); });
  searchValueSet.mockReset();
  forgetValueSets();
});

function mount(): HTMLElement {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(TopographyPicker, { site: null, summary: '', valueSet: 'vs', frequentSites: [] }) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } })).mount(root);
  mounted.push({ app, root });
  return root;
}

const openRegion = async (root: HTMLElement, title: string) => {
  ([...root.querySelectorAll('[data-testid="site-regions"] .lmain')].find((b) => b.textContent?.includes(title)) as HTMLElement).click();
  await flush();
};

describe('region with a single entry', () => {
  it('singleEntryWithSubSites_IsOpenedByItself', async () => {
    const root = mount();
    await flush();
    await openRegion(root, 'Region B');

    expect(root.querySelector('[data-testid="site-level"]')!.textContent).toContain('Upper part');
    expect(root.querySelector('.crumbs')!.textContent).toContain('Gland X');
  });

  it('severalEntries_StayClosed', async () => {
    const root = mount();
    await flush();
    await openRegion(root, 'Region T');

    expect(root.querySelector('[data-testid="site-level"]')!.textContent).toContain('Organ Y1');
    expect(root.querySelector('.crumbs')!.textContent).not.toContain('Organ');
  });
});
