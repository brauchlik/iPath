// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import type { ValueSetCode } from '../../src/api/valueSets';
import { morphologyOn } from '../../src/content/commentTypes';
import {
  defaultValueSet, effectiveToggle, ensureTitles, forgetValueSets, frequentSites, labelOf, loadValueSets, morphologyPattern, siteLevels, switchOf,
  titleOf, topographyPattern, valueSetOptions, wellFormed,
} from '../../src/content/valueSets';

// K1c: the value-set logic (patterns, resolution, titles) and the two pickers on a made-up value set; nothing here is ICD-O data.
const searchValueSet = vi.fn();
const valueSetTitles = vi.fn();
vi.mock('../../src/api/valueSets', async (original) => ({
  ...(await original<typeof import('../../src/api/valueSets')>()),
  searchValueSet: (...args: unknown[]) => searchValueSet(...args) as unknown,
  valueSetTitles: (...args: unknown[]) => (valueSetTitles(...args) as unknown) ?? gone(),
}));

const { default: MorphologyPicker } = await import('../../src/questionnaires/MorphologyPicker.vue');
const { default: TopographyPicker } = await import('../../src/questionnaires/TopographyPicker.vue');

const ok = <T,>(data: T) => Promise.resolve({ ok: true as const, status: 200, data });
const gone = () => Promise.resolve({ ok: false as const, status: 404, code: null, errors: {} });
const code = (c: string, title: string, extra: Partial<ValueSetCode> = {}): ValueSetCode => ({ code: c, title, pickable: true, hasChildren: false, path: [], ...extra });

describe('K1c patterns and resolution', () => {
  it.each([['9901/3', true], ['99011/3', true], ['9901A/3', true], ['9901/4', false], ['990', false], ['990-990', false], [' 9901/3', false], ['9901/33', false]])(
    'morphology pattern %s is %s', (c, valid) => expect(morphologyPattern.test(c)).toBe(valid),
  );

  it.each([['C91', true], ['C92.1', true], ['C92.1.100', true], ['C92.1.10', false], ['C91-C93', false], ['c91', false]])(
    'topography pattern %s is %s', (c, valid) => expect(topographyPattern.test(c)).toBe(valid),
  );

  it('wellFormed trims, and upper-cases a topography code only', () => {
    expect(wellFormed('topography', ' c92.1 ')).toBe('C92.1');
    expect(wellFormed('morphology', ' 9901/3 ')).toBe('9901/3');
    expect(wellFormed('morphology', '9901/9x')).toBeNull();
  });

  it.each([['C92.1', ['C92.1', 'C92']], ['C92.1.100', ['C92.1.100', 'C92.1', 'C92']], ['C91', ['C91']]])('siteLevels %s walks up to %j', (c, levels) => {
    expect(siteLevels(c)).toEqual(levels);
  });

  it('the group toggle wins when set, then the community, then off (a group override is never ignored)', () => {
    expect(effectiveToggle(null, null)).toBe(false);
    expect(effectiveToggle(null, true)).toBe(true);
    expect(effectiveToggle(false, true)).toBe(false);
    expect(effectiveToggle(true, false)).toBe(true);
    expect(effectiveToggle(undefined, undefined)).toBe(false);
  });

  it('switchOf maps null to inherit', () => {
    expect([switchOf(null), switchOf(true), switchOf(false), switchOf(undefined)]).toEqual(['inherit', 'on', 'off', 'inherit']);
  });

  it('knows the system default sets and a short list of frequent sites', () => {
    expect(defaultValueSet).toEqual({ morphology: 'icdo-morpho', topography: 'icdo-topo' });
    expect(frequentSites.every((c) => topographyPattern.test(c))).toBe(true);
  });

  it('offers the picker for a writable type with the field on, never on an image', () => {
    expect(morphologyOn(['Comment', 'FollowUp'], 'Comment', false)).toBe(true);
    expect(morphologyOn(['Comment'], 'FollowUp', false)).toBe(false);
    expect(morphologyOn(['Comment'], 'Note', true)).toBe(false);
    expect(morphologyOn(['Comment'], 'Comment', true)).toBe(false);
    expect(morphologyOn(['Comment'], null, false)).toBe(false);
    expect(morphologyOn(undefined, 'Comment', false)).toBe(false);
  });
});

describe('K1c value-set choices and titles', () => {
  const list = [
    { id: 'a-morpho', kind: 'morphology' as const, title: 'Morphology A', languages: ['en'], codeCount: 1 },
    { id: 'b-topo', kind: 'topography' as const, title: 'Topography B', languages: ['en'], codeCount: 1 },
    { id: 'c-morpho', kind: 'morphology' as const, title: 'Morphology C', languages: ['en'], codeCount: 1 },
  ];

  it('lists inherit first, then the sets of the kind; a stored id that is no longer loaded stays, marked', () => {
    expect(valueSetOptions(list, 'morphology', '', 'As the community', (id) => `${id} (gone)`).map((o) => o.value)).toEqual(['', 'a-morpho', 'c-morpho']);
    expect(valueSetOptions(list, 'topography', 'old-set', 'x', (id) => `${id} (gone)`)).toEqual([
      { value: '', label: 'x' }, { value: 'b-topo', label: 'Topography B' }, { value: 'old-set', label: 'old-set (gone)' },
    ]);
  });

  beforeEach(() => forgetValueSets());

  it('asks the server once per language and keeps an empty answer (no folder) too', async () => {
    const fetcher = vi.fn(() => ok<typeof list>([]));

    await loadValueSets('en', fetcher);
    await loadValueSets('en', fetcher);
    await loadValueSets('de', fetcher);

    expect(fetcher).toHaveBeenCalledTimes(2);
    expect(await loadValueSets('en', fetcher)).toEqual([]);
  });

  it('fetches only the titles it does not have, in one call, and falls back to the bare code', async () => {
    const fetcher = vi.fn((_set: string, _lang: string, codes: readonly string[]) => ok(Object.fromEntries(codes.filter((c) => c !== '9999/9').map((c) => [c, `Title ${c}`]))));

    await ensureTitles('set', 'en', ['9901/3', '9902/0', '9999/9'], fetcher);
    await ensureTitles('set', 'en', ['9901/3', '9903/1'], fetcher);

    expect(fetcher.mock.calls.map((c) => c[2])).toEqual([['9901/3', '9902/0', '9999/9'], ['9903/1']]);
    expect(labelOf('set', 'en', '9901/3')).toBe('9901/3 Title 9901/3');
    expect(labelOf('set', 'en', '9999/9')).toBe('9999/9');
    expect(labelOf('set', 'de', '9901/3')).toBe('9901/3');
    expect(titleOf(null, 'en', '9901/3')).toBe('');
  });

  it('keeps a code without a title when the server has no such set', async () => {
    await ensureTitles('missing', 'en', ['9901/3'], () => gone());

    expect(labelOf('missing', 'en', '9901/3')).toBe('9901/3');
  });
});

const mounted: { app: App; root: HTMLElement }[] = [];
const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: { 'shell.wizard.forms.noMatch': 'No match for {query}', 'shell.wizard.forms.listUnavailable': 'The list is not available' } } });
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

afterEach(() => {
  mounted.splice(0).forEach(({ app, root }) => {
    app.unmount();
    root.remove();
  });
  searchValueSet.mockReset();
  valueSetTitles.mockReset();
  forgetValueSets();
});

describe('K1c morphology picker (flat)', () => {
  const entries = [code('9901/3', 'Sample neoplasm A'), code('9902/0', 'Sample neoplasm B')];

  function mountPicker(valueSet: string | null = 'set') {
    const value = ref('');
    const root = mountWith(() => h(MorphologyPicker, { modelValue: value.value, valueSet, inputId: 'mp', 'onUpdate:modelValue': (v: string) => (value.value = v) }));
    return { root, value };
  }

  it('searches as the user types, lists the hits and stores only the code of the pick', async () => {
    searchValueSet.mockImplementation((_s: string, _l: string, query: { q?: string }) => ok({ items: entries.filter((e) => !query.q || e.title.toLowerCase().includes(query.q)), total: 2 }));
    const { root, value } = mountPicker();

    const input = root.querySelector<HTMLInputElement>('[data-testid="morphology-search"]')!;
    input.dispatchEvent(new Event('focus'));
    await flush();
    expect(root.querySelectorAll('[data-testid="morphology-option"]')).toHaveLength(2);
    input.value = 'neoplasm b';
    input.dispatchEvent(new Event('input'));
    await flush();
    const options = root.querySelectorAll('[data-testid="morphology-option"]');
    expect(options).toHaveLength(1);
    options[0]!.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));
    await flush();

    expect(value.value).toBe('9902/0');
    expect(root.querySelector('[data-testid="morphology-chosen"]')?.textContent).toContain('9902/0');
    expect(root.querySelector('[data-testid="morphology-chosen"]')?.textContent).toContain('Sample neoplasm B');
  });

  it('is usable from the keyboard: arrows move, Enter picks', async () => {
    searchValueSet.mockImplementation(() => ok({ items: entries, total: 2 }));
    const { root, value } = mountPicker();
    const input = root.querySelector<HTMLInputElement>('[data-testid="morphology-search"]')!;

    input.dispatchEvent(new Event('focus'));
    await flush();
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    await flush();

    expect(value.value).toBe('9902/0');
  });

  it('clears the pick with its own button', async () => {
    searchValueSet.mockImplementation(() => ok({ items: entries, total: 2 }));
    const { root, value } = mountPicker();
    value.value = '9901/3';
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="morphology-clear"]')!.click();
    await flush();

    expect(value.value).toBe('');
    expect(root.querySelector('[data-testid="morphology-search"]')).not.toBeNull();
  });

  it('falls back to a plain box with the pattern check when the server holds no value set', async () => {
    searchValueSet.mockImplementation(() => gone());
    const { root, value } = mountPicker();

    root.querySelector<HTMLInputElement>('[data-testid="morphology-search"]')!.dispatchEvent(new Event('focus'));
    await flush();
    const plain = root.querySelector<HTMLInputElement>('[data-testid="morphology-plain"]')!;
    plain.value = '9901/3';
    plain.dispatchEvent(new Event('input'));
    await flush();

    expect(value.value).toBe('9901/3');
    plain.value = 'nope';
    plain.dispatchEvent(new Event('input'));
    await flush();
    expect(root.querySelector('[role="alert"]')).not.toBeNull();
  });
});

describe('K1c topography picker (tree)', () => {
  const region = code('C91-C93', 'Sample region', { pickable: false, hasChildren: true });
  const siteTwo = code('C92', 'Sample site two', { hasChildren: true });
  const sites = [code('C91', 'Sample site one'), siteTwo];
  const parts = [code('C92.0', 'Sample part zero'), code('C92.1', 'Sample part one')];

  function answer(_set: string, _lang: string, query: { q?: string; parent?: string }) {
    if (query.q) return ok({ items: [{ ...parts[0]!, path: ['Sample region', 'Sample site two'] }], total: 1 });
    if (query.parent === 'C91-C93') return ok({ items: sites, total: 2 });
    if (query.parent === 'C92') return ok({ items: parts, total: 2 });
    if (query.parent) return ok({ items: [], total: 0 });
    return ok({ items: [region], total: 1 });
  }

  function mountPicker(valueSet: string | null = 'set') {
    const events: [string, string | undefined][] = [];
    const root = mountWith(() => h(TopographyPicker, {
      site: null, summary: 'x', valueSet,
      onMark: (c: string) => events.push(['mark', c]), onPick: (c: string) => events.push(['pick', c]), onSkip: () => events.push(['skip', undefined]),
    }));
    return { root, events };
  }

  beforeEach(() => {
    Object.defineProperty(window, 'matchMedia', {
      configurable: true,
      value: (query: string) => ({ matches: true, media: query, addEventListener: vi.fn(), removeEventListener: vi.fn() }),
    });
  });

  it('browses the tree: a heading, then a site, then a sub-site, and picks only a pickable node', async () => {
    searchValueSet.mockImplementation(answer);
    const { root, events } = mountPicker();
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="site-regions"] .lmain')!.click();
    await flush();
    const siteRows = [...root.querySelectorAll<HTMLElement>('[data-testid="site-level"] .lrow')];
    expect(siteRows.map((r) => r.querySelector('.tl')?.textContent)).toEqual(['Sample site one', 'Sample site two']);

    siteRows[1]!.querySelector<HTMLButtonElement>('.lmain')!.click();
    await flush();
    const partRows = [...root.querySelectorAll<HTMLElement>('[data-testid="site-level"] .lrow')];
    expect(partRows.map((r) => r.querySelector('.tl')?.textContent?.trim())).toEqual(expect.arrayContaining(['Sample part zero', 'Sample part one']));
    expect(root.querySelector('[data-testid="site-level"] .whole')?.textContent).toContain('C92');

    partRows.find((r) => r.textContent?.includes('C92.1'))!.querySelector<HTMLButtonElement>('.use')!.click();
    expect(events).toEqual([['pick', 'C92.1']]);
  });

  it('shows the frequent chips of the list it is given, only for codes the value set holds, and marks on a click', async () => {
    searchValueSet.mockImplementation(answer);
    valueSetTitles.mockImplementation((_s: string, _l: string, codes: string[]) => ok(Object.fromEntries(codes.filter((c) => c === 'C92.1').map((c) => [c, 'Sample part one']))));
    const events: string[] = [];
    const root = mountWith(() => h(TopographyPicker, {
      site: null, summary: 'x', valueSet: 'set', frequentSites: ['C92.1', 'C93'], onMark: (c: string) => events.push(c),
    }));
    await flush();

    const chips = [...root.querySelectorAll<HTMLButtonElement>('[data-testid="site-frequent"] .chip')];
    expect(chips.map((c) => c.textContent?.trim())).toEqual(['Sample part one']);
    chips[0]!.click();
    expect(events).toEqual(['C92.1']);
  });

  it('a heading (range) node has no pick button', async () => {
    searchValueSet.mockImplementation(answer);
    const { root } = mountPicker();
    await flush();

    expect(root.querySelector('[data-testid="site-regions"] .use')).toBeNull();
  });

  it('search finds a sub-site at any level and shows its path', async () => {
    searchValueSet.mockImplementation(answer);
    const { root, events } = mountPicker();
    await flush();

    const search = root.querySelector<HTMLInputElement>('[data-testid="site-search"]')!;
    search.value = 'part zero';
    search.dispatchEvent(new Event('input'));
    await flush();
    const tile = root.querySelector<HTMLButtonElement>('[data-testid="site-results"] .tile')!;

    expect(tile.textContent).toContain('Sample region › Sample site two');
    tile.click();
    expect(events).toEqual([['pick', 'C92.0']]);
  });

  it('says so when nothing matches the text, with the text in the message', async () => {
    searchValueSet.mockImplementation((_set: string, _lang: string, query: { q?: string }) => (query.q ? ok({ items: [], total: 0 }) : answer(_set, _lang, query)));
    const { root } = mountPicker();
    await flush();

    const search = root.querySelector<HTMLInputElement>('[data-testid="site-search"]')!;
    search.value = 'zzzz';
    search.dispatchEvent(new Event('input'));
    await flush();

    expect(root.querySelector('[data-testid="site-nomatch"]')!.textContent).toContain('zzzz');
  });

  it('searches by the text typed, not by code, and sends it with the language of the user', async () => {
    searchValueSet.mockImplementation(answer);
    const { root } = mountPicker();
    await flush();
    searchValueSet.mockClear();

    const search = root.querySelector<HTMLInputElement>('[data-testid="site-search"]')!;
    search.value = ' femu ';
    search.dispatchEvent(new Event('input'));
    await flush();

    expect(searchValueSet).toHaveBeenCalledWith('set', 'en', { q: 'femu', take: 8 });
  });

  it('tells when the body site list is not available, and why a typed text is refused', async () => {
    searchValueSet.mockImplementation(() => gone());
    const { root } = mountPicker();
    await flush();

    const plain = root.querySelector<HTMLInputElement>('[data-testid="site-plain"]')!;
    plain.value = 'femu';
    plain.dispatchEvent(new Event('input'));
    await flush();

    expect(root.querySelector('[data-testid="site-unavailable"]')!.textContent).toContain('not available');
    expect(plain.getAttribute('aria-invalid')).toBe('true');
    expect(root.querySelector('[data-testid="site-code-invalid"]')).not.toBeNull();
  });

  it('shows the not available message when no value set is configured at all', async () => {
    const { root } = mountPicker(null);
    await flush();

    expect(root.querySelector('[data-testid="site-unavailable"]')).not.toBeNull();
  });

  it('takes a typed code (pattern only) when the server holds no value set, and can still be skipped', async () => {
    searchValueSet.mockImplementation(() => gone());
    const { root, events } = mountPicker();
    await flush();

    const plain = root.querySelector<HTMLInputElement>('[data-testid="site-plain"]')!;
    plain.value = 'c92.1';
    plain.dispatchEvent(new Event('input'));
    await flush();
    root.querySelector<HTMLButtonElement>('[data-testid="site-plain-pick"]')!.click();
    root.querySelector<HTMLButtonElement>('[data-testid="site-skip"]')!.click();

    expect(events).toEqual([['pick', 'C92.1'], ['skip', undefined]]);
  });
});
