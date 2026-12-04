// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import type { ValueSetCode } from '../../src/api/valueSets';
import { forgetValueSets } from '../../src/content/valueSets';

// R42: the questionnaire's body sites use the tree picker in multi mode; the stored value stays the array of codes. Made-up value set.
const searchValueSet = vi.fn();
const valueSetTitles = vi.fn();
vi.mock('../../src/api/valueSets', async (original) => ({
  ...(await original<typeof import('../../src/api/valueSets')>()),
  searchValueSet: (...args: unknown[]) => searchValueSet(...args) as unknown,
  valueSetTitles: (...args: unknown[]) => valueSetTitles(...args) as unknown,
}));

const { default: BodySiteChips } = await import('../../src/questionnaires/BodySiteChips.vue');
const { default: TopographyPicker } = await import('../../src/questionnaires/TopographyPicker.vue');

const ok = <T,>(data: T) => Promise.resolve({ ok: true as const, status: 200, data });
const code = (c: string, title: string, extra: Partial<ValueSetCode> = {}): ValueSetCode => ({ code: c, title, pickable: true, hasChildren: false, path: [], ...extra });
const femur = code('C40.2', 'Femur', { path: ['Bones'] });
const bones = code('C40-C41', 'Bones', { pickable: false, hasChildren: true });

function answer(_set: string, _lang: string, query: { q?: string; parent?: string }) {
  if (query.q) return ok({ items: query.q === 'femu' ? [femur] : [], total: query.q === 'femu' ? 1 : 0 });
  if (query.parent === 'C40-C41') return ok({ items: [femur, code('C40.3', 'Fibula')], total: 2 });
  if (query.parent) return ok({ items: [], total: 0 });
  return ok({ items: [bones], total: 1 });
}

const mounted: { app: App; root: HTMLElement }[] = [];
const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: { 'questionnaire.bodySites.add': 'Add body sites', 'questionnaire.bodySites.done': 'Done' } } });
const flush = async () => {
  for (let i = 0; i < 8; i++) await nextTick();
  await new Promise((resolve) => setTimeout(resolve, 260));
  for (let i = 0; i < 8; i++) await nextTick();
};

function mountWith(render: () => ReturnType<typeof h>) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ setup: () => render });
  app.use(i18n()).mount(root);
  mounted.push({ app, root });
  return root;
}

beforeEach(() => {
  Object.defineProperty(window, 'matchMedia', {
    configurable: true,
    value: (query: string) => ({ matches: true, media: query, addEventListener: vi.fn(), removeEventListener: vi.fn() }),
  });
  searchValueSet.mockImplementation(answer);
  valueSetTitles.mockImplementation(() => ok({}));
});

afterEach(() => {
  mounted.splice(0).forEach(({ app, root }) => {
    app.unmount();
    root.remove();
  });
  searchValueSet.mockReset();
  valueSetTitles.mockReset();
  forgetValueSets();
});

function mountChips(initial: string[]) {
  const value = ref(initial);
  const root = mountWith(() => h(BodySiteChips, { modelValue: value.value, inputId: 'q-sites', 'onUpdate:modelValue': (v: string[]) => (value.value = v) }));
  return { root, value };
}

describe('body sites with the tree picker', () => {
  it('opensThePicker_OnlyOnRequest_AndFindsSitesByText', async () => {
    const { root } = mountChips([]);
    await flush();
    expect(root.querySelector('[data-testid="site-picker"]')).toBeNull();
    expect(searchValueSet).not.toHaveBeenCalled();

    (root.querySelector('[data-testid="body-sites-open"]') as HTMLElement).click();
    await flush();
    const search = root.querySelector<HTMLInputElement>('[data-testid="site-search"]')!;
    search.value = 'femu';
    search.dispatchEvent(new Event('input'));
    await flush();

    expect(root.querySelector('[data-testid="site-results"]')!.textContent).toContain('Femur');
    expect(root.querySelector('[data-testid="site-skip"]')).toBeNull();
  });

  it('pick_StoresCodesAsAnArray_AndSecondPickOfTheSameCodeRemovesIt', async () => {
    const { root, value } = mountChips(['C77']);
    (root.querySelector('[data-testid="body-sites-open"]') as HTMLElement).click();
    await flush();
    const search = root.querySelector<HTMLInputElement>('[data-testid="site-search"]')!;
    search.value = 'femu';
    search.dispatchEvent(new Event('input'));
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="site-results"] .tile')!.click();
    await nextTick();
    expect(value.value).toEqual(['C77', 'C40.2']);
    expect(root.querySelectorAll('[data-testid="body-site-chip"]')).toHaveLength(2);

    root.querySelector<HTMLButtonElement>('[data-testid="site-results"] .tile')!.click();
    await nextTick();
    expect(value.value).toEqual(['C77']);
  });

  it('browse_TheTreeShowsTheFinerCodes_AndAClickOnALeafPicksItAtOnce', async () => {
    const { root, value } = mountChips([]);
    (root.querySelector('[data-testid="body-sites-open"]') as HTMLElement).click();
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="site-regions"] .lmain')!.click();
    await flush();
    const rows = [...root.querySelectorAll('[data-testid="site-level"] .lrow')];
    expect(rows.map((r) => r.textContent)).toEqual([expect.stringContaining('Femur'), expect.stringContaining('Fibula')]);
    (rows[1]!.querySelector('.lmain') as HTMLElement).click();
    await nextTick();

    expect(value.value).toEqual(['C40.3']);
  });

  it('remove_TheChipCross_DropsTheCode', async () => {
    const { root, value } = mountChips(['C40.2', 'C40.3']);
    await flush();

    (root.querySelector('[data-testid="body-site-chip"] button') as HTMLElement).click();
    await nextTick();

    expect(value.value).toEqual(['C40.3']);
  });

  it('wizardMode_StillMarksAndSkips_WhenNotMultiple', async () => {
    const events: string[] = [];
    const root = mountWith(() => h(TopographyPicker, { site: null, summary: 'x', valueSet: 'set', onMark: (c: string) => events.push(`mark ${c}`), onPick: (c: string) => events.push(`pick ${c}`) }));
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="site-regions"] .lmain')!.click();
    await flush();
    (root.querySelector('[data-testid="site-level"] .lrow .lmain') as HTMLElement).click();

    expect(events).toEqual(['mark C40.2']);
    expect(root.querySelector('[data-testid="site-skip"]')).not.toBeNull();
  });
});
