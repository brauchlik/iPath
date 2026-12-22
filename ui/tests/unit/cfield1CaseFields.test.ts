// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter } from 'vue-router';
import en from '../../src/locales/en.json';
import de from '../../src/locales/de.json';
import fr from '../../src/locales/fr.json';
import { unflatten } from '../../src/i18n/locale';
import type { GroupDetails } from '../../src/api/types';
import CaseEditHead from '../../src/components/CaseEditHead.vue';
import GroupSettingsPanel from '../../src/components/GroupSettingsPanel.vue';

// CFIELD1: "show case type" / "show subtitle". The wizard and the case edit head offer the field only while the group's effective value is on (absent = on); the group
// settings panel offers inherit / on / off for each and sends the choice in the one versioned PUT; the labels exist in en, de and fr.
const ok = <T,>(data: T) => ({ ok: true, status: 200, data });

vi.mock('../../src/api/content', async (original) => ({
  ...(await original<Record<string, unknown>>()),
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getGroupForms: () => Promise.resolve(ok({ site: null, matchedAt: null, forms: [] })),
}));

const { default: CaseWizard } = await import('../../src/components/CaseWizard.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const calls: { url: string; method: string; body: Record<string, unknown> | null }[] = [];

vi.stubGlobal('fetch', (input: string, init?: RequestInit) => {
  if (String(input).startsWith('/api/value-sets')) return Promise.resolve(new Response('[]', { status: 200, headers: { 'Content-Type': 'application/json' } }));
  calls.push({ url: String(input), method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null });
  return Promise.resolve(new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } }));
});

async function settle() {
  for (let i = 0; i < 8; i++) {
    await Promise.resolve();
    await nextTick();
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) as never } });

async function mountWith(component: object, props: Record<string, unknown>) {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/', component: { render: () => h('p', 'home') } }, { path: '/:rest(.*)', component: { render: () => h('p', 'x') } }] });
  await router.push('/');
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(component, props) });
  app.use(i18n()).use(router).mount(root);
  mounted.push({ app, root });
  await settle();
  return root;
}

beforeEach(() => {
  window.matchMedia = (() => ({ matches: false, addEventListener: () => undefined, removeEventListener: () => undefined })) as never;
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  calls.length = 0;
});

const wizardGroup = (over: Record<string, unknown> = {}) => ({ id: 'group-1', name: 'Sample group', blindOpinions: 'Never', caseTemplate: null, caseTypes: [], hasGeneralForm: false, valueSets: {}, caseAssist: false, ...over });
const wizard = (over: Record<string, unknown> = {}) => mountWith(CaseWizard, { group: wizardGroup(over) as never, draft: null, onCreated: () => undefined });
const q = (root: HTMLElement, id: string) => root.querySelector(`[data-testid="${id}"]`);

describe('the case wizard', () => {
  it('offers the subtitle and the case type chips while the group shows them (an absent value counts as shown)', async () => {
    const root = await wizard();

    expect(q(root, 'wizard-case')).not.toBeNull();
    expect(q(root, 'wizard-subtitle')).not.toBeNull();
    expect(q(root, 'wizard-types')).not.toBeNull();
  });

  it('shows both when the effective values are on', async () => {
    const root = await wizard({ showCaseType: true, showSubtitle: true });

    expect(q(root, 'wizard-subtitle')).not.toBeNull();
    expect(q(root, 'wizard-types')).not.toBeNull();
  });

  it('hides the subtitle when it is off, and keeps the case type', async () => {
    const root = await wizard({ showSubtitle: false });

    expect(q(root, 'wizard-subtitle')).toBeNull();
    expect(q(root, 'wizard-types')).not.toBeNull();
  });

  it('hides the case type chips when they are off, and keeps the subtitle', async () => {
    const root = await wizard({ showCaseType: false });

    expect(q(root, 'wizard-types')).toBeNull();
    expect(q(root, 'wizard-subtitle')).not.toBeNull();
  });
});

describe('the case edit head', () => {
  const head = (showSubtitle?: boolean) => mountWith(CaseEditHead, { title: 'T', subtitle: 'Stored subtitle', accessionNo: '', titleErrorKey: '', ...(showSubtitle === undefined ? {} : { showSubtitle }) });

  it('shows the subtitle field by default and when on', async () => {
    expect(q(await head(), 'edit-subtitle')).not.toBeNull();
    expect(q(await head(true), 'edit-subtitle')).not.toBeNull();
  });

  it('shows no subtitle field when it is off', async () => {
    expect(q(await head(false), 'edit-subtitle')).toBeNull();
  });
});

const types = ['Comment', 'FinalAssessment', 'FollowUp'] as const;
const group = (caseFields: GroupDetails['caseFields']): GroupDetails => ({
  id: 'g1', name: 'Bone tumours', communityId: 'c1', communityName: 'iPath', communitySlug: 'ipath', membershipMode: 'Own',
  access: { isMember: true, isModerator: true, canManage: true, canConfigure: true, canStartCase: true }, unreadCount: 0, totalCount: 0, moderators: [], members: [], memberCount: 0,
  description: null, blindOpinions: 'Optional', caseTemplate: null, hasGeneralForm: false, caseTypes: [],
  commentTypes: types.map((type) => ({ type, own: null, effective: type === 'Comment', ownMorphology: null, effectiveMorphology: false })),
  valueSets: { morphology: null, topography: null, effectiveMorphology: 'icdo-morpho', effectiveTopography: 'icdo-topo' },
  caseFields, version: 7,
});
const inherited = { own: null, effective: true, community: true };

describe('the group settings panel', () => {
  it('has inherit, on and off for each of the two switches, showing the group\'s own value', async () => {
    const root = await mountWith(GroupSettingsPanel, { group: group({ showCaseType: { own: false, effective: false, community: true }, showSubtitle: inherited }), onSaved: () => undefined });

    for (const field of ['showCaseType', 'showSubtitle']) {
      expect([...root.querySelectorAll(`[data-setting="${field}"] button`)].map((b) => b.getAttribute('data-value'))).toEqual(['inherit', 'on', 'off']);
    }

    expect(root.querySelector('[data-setting="showCaseType"] button.on')?.getAttribute('data-value')).toBe('off');
    expect(root.querySelector('[data-setting="showSubtitle"] button.on')?.getAttribute('data-value')).toBe('inherit');
  });

  it('sends the changed choices in the one versioned PUT', async () => {
    const root = await mountWith(GroupSettingsPanel, { group: group({ showCaseType: inherited, showSubtitle: inherited }), onSaved: () => undefined });

    root.querySelector<HTMLButtonElement>('[data-setting="showCaseType"] button[data-value="off"]')!.click();
    root.querySelector<HTMLButtonElement>('[data-setting="showSubtitle"] button[data-value="on"]')!.click();
    await nextTick();
    root.querySelector<HTMLButtonElement>('[data-testid="settings-save"]')!.click();
    await settle();

    expect(calls).toEqual([{ url: '/api/groups/g1/settings', method: 'PUT', body: { version: 7, showCaseType: 'off', showSubtitle: 'on' } }]);
  });
});

describe('the labels', () => {
  const keys = [
    'admin.community.showCaseType', 'admin.community.showCaseTypeHint', 'admin.community.showSubtitle', 'admin.community.showSubtitleHint',
    'shell.settings.showCaseType.label', 'shell.settings.showSubtitle.label', 'shell.settings.caseField.explain', 'shell.settings.caseField.inherit',
    'shell.settings.caseField.on', 'shell.settings.caseField.off', 'shell.settings.caseField.hint.inheritOn', 'shell.settings.caseField.hint.inheritOff',
    'shell.settings.caseField.hint.on', 'shell.settings.caseField.hint.off',
  ];

  it.each([['en', en], ['de', de], ['fr', fr]])('are in %s', (_name, messages) => {
    for (const key of keys) expect((messages as Record<string, string>)[key], key).toBeTruthy();
  });

  it('give each language its own words', () => {
    expect(de['shell.settings.showCaseType.label' as keyof typeof de]).not.toBe(en['shell.settings.showCaseType.label' as keyof typeof en]);
    expect(fr['shell.settings.showSubtitle.label' as keyof typeof fr]).not.toBe(en['shell.settings.showSubtitle.label' as keyof typeof en]);
  });
});
