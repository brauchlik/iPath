// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import type { GroupDetails } from '../../src/api/types';
import GroupSettingsPanel from '../../src/components/GroupSettingsPanel.vue';
import { forgetValueSets } from '../../src/content/valueSets';

// K1c: the group settings panel's two value-set selects and per-type morphology switches ride the one versioned PUT; a refused id is said under its field.
type Call = { url: string; method: string; body: Record<string, unknown> | null };
const calls: Call[] = [];
let list: unknown[] = [];
let answer: { status: number; body: unknown } = { status: 200, body: {} };

vi.stubGlobal('fetch', (input: string, init?: RequestInit) => {
  const json = (status: number, body: unknown) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': status === 200 ? 'application/json' : 'application/problem+json' } }));
  if (String(input).startsWith('/api/value-sets')) return json(200, list);
  calls.push({ url: String(input), method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null });
  return json(answer.status, answer.body);
});

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 10; i++) await nextTick();
  await new Promise((resolve) => setTimeout(resolve, 0));
  for (let i = 0; i < 10; i++) await nextTick();
};

function mount(group: GroupDetails, onSaved: (v: unknown) => void = () => undefined) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(GroupSettingsPanel, { group, onSaved });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).mount(root);
  mounted.push({ app, root });
  return root;
}

afterEach(() => {
  mounted.splice(0).forEach(({ app, root }) => {
    app.unmount();
    root.remove();
  });
  calls.length = 0;
  list = [];
  answer = { status: 200, body: {} };
  forgetValueSets();
});

const types = ['Comment', 'FinalAssessment', 'FollowUp'] as const;
const group = (own: { morphology?: string | null; topography?: string | null } = {}, toggles: Record<string, boolean | null> = {}): GroupDetails => ({
  id: 'g1', name: 'Bone tumours', communityId: 'c1', communityName: 'iPath', communitySlug: 'ipath', membershipMode: 'Own',
  access: { isMember: true, isModerator: true, canManage: true, canConfigure: true, canStartCase: true }, unreadCount: 0, totalCount: 0, moderators: [], members: [], memberCount: 0,
  description: null, blindOpinions: 'Optional', caseTemplate: null, hasGeneralForm: false, caseTypes: [],
  commentTypes: types.map((type) => ({ type, own: null, effective: type === 'Comment', ownMorphology: toggles[type] ?? null, effectiveMorphology: toggles[type] ?? false })),
  valueSets: { morphology: own.morphology ?? null, topography: own.topography ?? null, effectiveMorphology: 'icdo-morpho', effectiveTopography: 'icdo-topo' },
  version: 7,
});

const sets = [
  { id: 'icdo-morpho', kind: 'morphology', title: 'Sample morphology set', languages: ['en'], codeCount: 1 },
  { id: 'icdo-morpho-4', kind: 'morphology', title: 'Sample morphology set 4', languages: ['en'], codeCount: 1 },
  { id: 'icdo-topo', kind: 'topography', title: 'Sample topography set', languages: ['en'], codeCount: 1 },
];

function choose(root: HTMLElement, selector: string, value: string) {
  const select = root.querySelector<HTMLSelectElement>(selector)!;
  select.value = value;
  select.dispatchEvent(new Event('change'));
}

describe('K1c group settings', () => {
  it('offers the loaded sets of each kind with an inherit choice, and the three switches', async () => {
    list = sets;
    const root = mount(group({ morphology: 'icdo-morpho-4' }, { FollowUp: true }));
    await flush();

    const morphology = root.querySelector<HTMLSelectElement>('#set-morphologyValueSet')!;
    expect([...morphology.options].map((o) => o.value)).toEqual(['', 'icdo-morpho', 'icdo-morpho-4']);
    expect(morphology.value).toBe('icdo-morpho-4');
    expect([...root.querySelector<HTMLSelectElement>('#set-topographyValueSet')!.options].map((o) => o.value)).toEqual(['', 'icdo-topo']);
    for (const type of types) expect(root.querySelectorAll(`[data-setting="morphologyField.${type}"] button`)).toHaveLength(3);
    expect(root.querySelector('[data-setting="morphologyField.FollowUp"] button.on')?.getAttribute('data-value')).toBe('on');
    expect(root.querySelector('[data-setting="morphologyField.Comment"] button.on')?.getAttribute('data-value')).toBe('inherit');
  });

  it('sends the changed choices in the one versioned PUT; an empty id returns to the community', async () => {
    list = sets;
    const root = mount(group({ topography: 'icdo-topo' }));
    await flush();

    choose(root, '#set-morphologyValueSet', 'icdo-morpho-4');
    choose(root, '#set-topographyValueSet', '');
    root.querySelector<HTMLButtonElement>('[data-setting="morphologyField.FinalAssessment"] button[data-value="on"]')!.click();
    await nextTick();
    root.querySelector<HTMLButtonElement>('[data-testid="settings-save"]')!.click();
    await flush();

    expect(calls).toEqual([{
      url: '/api/groups/g1/settings', method: 'PUT',
      body: { version: 7, morphologyValueSet: 'icdo-morpho-4', topographyValueSet: '', morphologyField: { FinalAssessment: 'on' } },
    }]);
  });

  it('is read-only with a note when the server has no value sets, and the switches still work', async () => {
    const root = mount(group());
    await flush();

    expect(root.querySelector<HTMLSelectElement>('#set-morphologyValueSet')!.disabled).toBe(true);
    expect(root.querySelector('[data-setting="morphologyValueSet"] .hint')?.textContent).toContain('No value sets are loaded');
    expect(root.querySelector<HTMLButtonElement>('[data-setting="morphologyField.Comment"] button[data-value="on"]')!.disabled).toBe(false);
  });

  it('says under the field that was changed when the server refuses a value set', async () => {
    list = sets;
    answer = { status: 400, body: { status: 400, code: 'ValueSet.Unknown' } };
    const root = mount(group());
    await flush();

    choose(root, '#set-topographyValueSet', 'icdo-topo');
    await nextTick();
    root.querySelector<HTMLButtonElement>('[data-testid="settings-save"]')!.click();
    await flush();

    expect(root.querySelector('[data-setting="topographyValueSet"] [data-testid="setting-message"]')?.textContent).toContain('value set');
    expect(root.querySelector('[data-setting="morphologyValueSet"] [data-testid="setting-message"]')).toBeNull();
  });

  it('keeps a stored id that is no longer loaded selectable, marked as not loaded', async () => {
    list = sets;
    const root = mount(group({ morphology: 'removed-later' }));
    await flush();

    const morphology = root.querySelector<HTMLSelectElement>('#set-morphologyValueSet')!;
    expect(morphology.value).toBe('removed-later');
    expect([...morphology.options].find((o) => o.value === 'removed-later')?.textContent).toContain('not loaded');
  });
});
