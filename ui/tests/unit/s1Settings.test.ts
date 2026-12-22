// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import type { GroupDetails } from '../../src/api/types';
import GroupSettingsPanel from '../../src/components/GroupSettingsPanel.vue';
import SystemSettingsTab from '../../src/admin/SystemSettingsTab.vue';
import { periodRange, type SystemSettings } from '../../src/api/system';
import { offeredLocales } from '../../src/session/useSystemStatus';

// S1 and X12: the group settings panel sends ONE request per Save, with the version of the read; a stale save is said out loud. The system
// settings tab does the same. The language switcher offers only the active languages (English always).
type Call = { url: string; method: string; body: Record<string, unknown> | null };
const calls: Call[] = [];
let answer: { status: number; body: unknown } = { status: 200, body: {} };

vi.stubGlobal('fetch', (input: string, init?: RequestInit) => {
  // K1c: the panel also reads the list of value sets (no folder here); that read is not a save.
  if (String(input).startsWith('/api/value-sets')) return Promise.resolve(new Response('[]', { status: 200, headers: { 'Content-Type': 'application/json' } }));
  calls.push({ url: String(input), method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null });
  if (String(input) === '/api/communities') return Promise.resolve(new Response('[]', { status: 200, headers: { 'Content-Type': 'application/json' } }));
  const { status, body } = answer;
  return Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': status === 200 ? 'application/json' : 'application/problem+json' } }));
});

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 8; i++) await nextTick();
};
const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } });

function mount(component: object, props: Record<string, unknown>) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(component, props);
  app.use(i18n()).mount(root);
  mounted.push({ app, root });
  return root;
}

afterEach(() => {
  for (const { app } of mounted.splice(0)) app.unmount();
  document.body.innerHTML = '';
  calls.length = 0;
  answer = { status: 200, body: {} };
});

const group = (): GroupDetails => ({
  id: 'g1', name: 'Bone tumours', communityId: 'c1', communityName: 'iPath', communitySlug: 'ipath', membershipMode: 'Own',
  access: { isMember: true, isModerator: true, canManage: true, canConfigure: true, canStartCase: true }, unreadCount: 0, totalCount: 0, moderators: [], members: [], memberCount: 0,
  description: null, blindOpinions: 'Optional', caseTemplate: null, hasGeneralForm: false, caseTypes: [], commentTypes: [],
  valueSets: { morphology: null, topography: null, effectiveMorphology: 'icdo-morpho', effectiveTopography: 'icdo-topo' }, version: 7,
});

function type(root: HTMLElement, selector: string, value: string) {
  const field = root.querySelector<HTMLInputElement | HTMLTextAreaElement>(selector)!;
  field.value = value;
  field.dispatchEvent(new Event('input'));
}

describe('GroupSettingsPanel', () => {
  it('Save_SeveralSettingsChanged_SendsOneRequestWithTheVersionOfTheRead', async () => {
    const saved: unknown[] = [];
    answer = { status: 200, body: { ...group(), version: 9, name: 'Renamed', description: 'Short.', blindOpinions: 'Default' } };
    const root = mount(GroupSettingsPanel, { group: group(), onSaved: (v: unknown) => saved.push(v) });
    type(root, '#set-name', 'Renamed');
    type(root, '#set-description', 'Short.');
    root.querySelector<HTMLButtonElement>('[data-setting="blindOpinions"] button[data-value="Default"]')!.click();
    await nextTick();

    root.querySelector<HTMLButtonElement>('[data-testid="settings-save"]')!.click();
    await flush();

    expect(calls).toHaveLength(1);
    expect(calls[0]).toEqual({ url: '/api/groups/g1/settings', method: 'PUT', body: { version: 7, name: 'Renamed', description: 'Short.', blindOpinions: 'Default' } });
    expect(saved).toHaveLength(1);
    expect(saved[0]).toMatchObject({ version: 9, name: 'Renamed' });
  });

  it('Panel_HasNoCaseWizardSetting_AfterWIZ4', () => {
    const root = mount(GroupSettingsPanel, { group: group(), onSaved: () => undefined });

    expect(root.querySelector('[data-setting="wizardKind"]')).toBeNull();
    expect(root.querySelector('[data-setting="caseTypes"]')).not.toBeNull();
    expect(root.textContent).not.toContain('Case wizard');
  });

  it('Save_SomeoneElseSavedFirst_SaysSoAndEmitsNothing', async () => {
    const saved: unknown[] = [];
    answer = { status: 409, body: { status: 409, code: 'Conflict.Concurrency' } };
    const root = mount(GroupSettingsPanel, { group: group(), onSaved: (v: unknown) => saved.push(v) });
    type(root, '#set-description', 'Mine.');
    await nextTick();

    root.querySelector<HTMLButtonElement>('[data-testid="settings-save"]')!.click();
    await flush();

    expect(calls).toHaveLength(1);
    expect(root.querySelector('[data-testid="settings-general"]')?.textContent).toContain('Reload the page');
    expect(saved).toHaveLength(0);
  });

  it('Save_OneFieldRefused_ShowsTheMessageUnderThatField', async () => {
    answer = { status: 400, body: { status: 400, code: 'Group.NameLength' } };
    const root = mount(GroupSettingsPanel, { group: group(), onSaved: () => undefined });
    type(root, '#set-name', 'ab');
    await nextTick();

    root.querySelector<HTMLButtonElement>('[data-testid="settings-save"]')!.click();
    await flush();

    expect(calls).toHaveLength(1);
    expect(root.querySelector('[data-setting="name"] [data-testid="setting-message"]')).not.toBeNull();
  });
});

const settings = (): SystemSettings => ({
  defaultCommunityId: null, contactAddress: null, draftRetentionDays: 30, eventLogRetentionDays: 365, readOnly: false, readOnlyMessage: null, activeLanguages: null, adminSetsImportedPasswords: false, version: '123',
});

describe('SystemSettingsTab', () => {
  it('Save_ReadOnlyOnAndADayCountChanged_SendsOneRequestWithEveryFieldAndTheVersion', async () => {
    answer = { status: 200, body: { ...settings(), readOnly: true, draftRetentionDays: 14, version: '124' } };
    const root = mount(SystemSettingsTab, { settings: settings(), onSaved: () => undefined });
    await flush();
    root.querySelector<HTMLButtonElement>('[data-testid="system-read-only"]')!.click();
    type(root, '[data-testid="system-draft-days"]', '14');
    await nextTick();

    root.querySelector<HTMLButtonElement>('[data-testid="system-save"]')!.click();
    await flush();

    const puts = calls.filter((c) => c.method === 'PUT');
    expect(puts).toHaveLength(1);
    expect(puts[0]).toEqual({
      url: '/api/admin/settings', method: 'PUT',
      body: { defaultCommunityId: null, contactAddress: null, draftRetentionDays: 14, eventLogRetentionDays: 365, errorLogRetentionDays: 30, readOnly: true, readOnlyMessage: null, activeLanguages: null, adminSetsImportedPasswords: false, caseAssistEnabled: false, caseAssistModel: '', allowExternalAi: false, openSignUp: false, recordSignInAddress: false, mailPerNewCase: true, summaryTemplate: null, titleTemplate: null, version: '123' },
    });
  });

  it('Save_Stale_SaysSomeoneElseChangedIt', async () => {
    answer = { status: 409, body: { status: 409, code: 'Conflict.Concurrency' } };
    const root = mount(SystemSettingsTab, { settings: settings(), onSaved: () => undefined });
    await flush();
    root.querySelector<HTMLButtonElement>('[data-testid="system-read-only"]')!.click();
    await nextTick();

    root.querySelector<HTMLButtonElement>('[data-testid="system-save"]')!.click();
    await flush();

    expect(root.querySelector('[data-testid="system-message"]')?.textContent).toContain('Reload the page');
  });
});

describe('offeredLocales', () => {
  it.each([
    [null, 'en', ['en', 'de', 'fr']],
    [['en', 'de'], 'en', ['en', 'de']],
    [['en'], 'en', ['en']],
    [['de'], 'en', ['en', 'de']],
    [['en'], 'fr', ['en', 'fr']],
  ] as const)('offeredLocales_Active%j_Current%s_Gives%j', (active, current, expected) => {
    expect(offeredLocales(['en', 'de', 'fr'], active as readonly string[] | null, current)).toEqual(expected);
  });
});

describe('periodRange', () => {
  const now = new Date('2026-11-13T10:00:00Z');

  it.each([['', 30], ['7d', 7]] as const)('periodRange_%s_StartsDaysBack', (period, days) => {
    expect(new Date(periodRange(period, now).from!).getTime()).toBe(now.getTime() - days * 24 * 60 * 60 * 1000);
  });

  it('periodRange_All_HasNoBounds', () => {
    expect(periodRange('all', now)).toEqual({ from: null, to: null });
  });

  it('periodRange_Today_StartsAtMidnightOfTheLocalDay', () => {
    const from = new Date(periodRange('today', now).from!);
    expect([from.getHours(), from.getMinutes()]).toEqual([0, 0]);
    expect(from.getTime()).toBeLessThanOrEqual(now.getTime());
  });
});
