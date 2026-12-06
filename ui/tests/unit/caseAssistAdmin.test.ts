// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import SystemSettingsTab from '../../src/admin/SystemSettingsTab.vue';
import type { SystemSettings } from '../../src/api/system';
import WizardAiLine from '../../src/components/WizardAiLine.vue';

// AI1b: the case assist block of the system settings (the external switch is a sensitive function: on needs the code check, off is free; a provider that is not
// used shows its reason and an http provider its warning; no address or key is ever shown) and the AI line of the wizard.
const gate = vi.hoisted(() => ({ allow: false }));
vi.mock('../../src/account/stepUp', () => ({ ensureTwoFactor: () => Promise.resolve(gate.allow) }));

const puts: Record<string, unknown>[] = [];
vi.stubGlobal('fetch', (input: string, init?: RequestInit) => {
  if (init?.method === 'PUT') puts.push(JSON.parse(String(init.body)) as Record<string, unknown>);
  return Promise.resolve(new Response(String(input) === '/api/communities' ? '[]' : JSON.stringify(puts.at(-1) ?? {}), { status: 200, headers: { 'Content-Type': 'application/json' } }));
});

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 8; i++) await nextTick();
};

function mount(component: object, props: Record<string, unknown>) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(component, props);
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).mount(root);
  mounted.push({ app, root });
  return root;
}

afterEach(() => {
  for (const { app } of mounted.splice(0)) app.unmount();
  document.body.innerHTML = '';
  puts.length = 0;
  gate.allow = false;
});

const settings = (): SystemSettings => ({
  defaultCommunityId: null, contactAddress: null, draftRetentionDays: 30, eventLogRetentionDays: 365, readOnly: false, readOnlyMessage: null, activeLanguages: null,
  adminSetsImportedPasswords: false, version: '1', caseAssistEnabled: true, caseAssistModel: null, allowExternalAi: false,
  caseAssistModels: [{ name: 'local', model: 'm1', external: false }],
  caseAssistDefaultModel: 'local',
  caseAssistToday: { calls: 12, tokens: 500, maxCalls: 300, maxTokens: 1000000 },
  caseAssistProviders: [
    { name: 'local', kind: 'openai', model: 'm1', external: false, unencrypted: true, usable: true, problem: null },
    { name: 'broken', kind: 'openai', model: 'm2', external: true, unencrypted: false, usable: false, problem: 'BaseUrl uses http to a public address; use https' },
  ],
});

describe('the case assist block of the system settings', () => {
  it('Providers_ListedReadOnly_WithTheWarningAndTheReason', async () => {
    const root = mount(SystemSettingsTab, { settings: settings(), onSaved: () => undefined });
    await flush();

    const list = root.querySelector('[data-testid="system-ai-providers"]')!;
    expect(list.querySelectorAll('li')).toHaveLength(2);
    expect(root.querySelector('[data-testid="system-ai-unencrypted"]')!.textContent).toContain('unencrypted (private network)');
    expect(root.querySelector('[data-testid="system-ai-problem"]')!.textContent).toContain('not used: BaseUrl uses http to a public address');
    expect(root.querySelector('[data-testid="system-ai-cap"]')!.textContent).toContain('12 of 300 calls today');
    expect(list.querySelector('input, select, button')).toBeNull();
  });

  it('ExternalSwitch_OnWithoutTheCodeCheck_GoesBack_AndIsNotSaved', async () => {
    const root = mount(SystemSettingsTab, { settings: settings(), onSaved: () => undefined });
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="system-ai-external"]')!.click();
    await flush();

    expect(root.querySelector('[data-testid="system-ai-external"]')!.getAttribute('aria-checked')).toBe('false');
    expect(root.querySelector('[data-testid="system-save"]')).toBeNull();
  });

  it('ExternalSwitch_OnWithTheCodeCheck_StaysAndIsSavedWithTheOtherFields', async () => {
    gate.allow = true;
    const root = mount(SystemSettingsTab, { settings: settings(), onSaved: () => undefined });
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="system-ai-external"]')!.click();
    await flush();
    root.querySelector<HTMLButtonElement>('[data-testid="system-save"]')!.click();
    await flush();

    expect(puts).toHaveLength(1);
    expect(puts[0]).toMatchObject({ allowExternalAi: true, caseAssistEnabled: true, caseAssistModel: '' });
  });
});

// SIGNIN1: recording the network address of sign-ins is a sensitive function as well: on needs the code check, off is free.
describe('the sign-in address switch of the system settings', () => {
  it('RecordAddress_OnWithoutTheCodeCheck_GoesBack', async () => {
    const root = mount(SystemSettingsTab, { settings: settings(), onSaved: () => undefined });
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="system-record-sign-in-address"]')!.click();
    await flush();

    expect(root.querySelector('[data-testid="system-record-sign-in-address"]')!.getAttribute('aria-checked')).toBe('false');
  });

  it('RecordAddress_OnWithTheCodeCheck_Stays_OffIsFree', async () => {
    gate.allow = true;
    const root = mount(SystemSettingsTab, { settings: { ...settings(), recordSignInAddress: false }, onSaved: () => undefined });
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="system-record-sign-in-address"]')!.click();
    await flush();
    expect(root.querySelector('[data-testid="system-record-sign-in-address"]')!.getAttribute('aria-checked')).toBe('true');

    gate.allow = false;
    root.querySelector<HTMLButtonElement>('[data-testid="system-record-sign-in-address"]')!.click();
    await flush();
    expect(root.querySelector('[data-testid="system-record-sign-in-address"]')!.getAttribute('aria-checked')).toBe('false');
  });
});

describe('the AI line', () => {
  it('Running_ShowsTheSpinnerLine_NoProvenanceYet', async () => {
    const root = mount(WizardAiLine, { line: { kind: 'running' }, source: null });
    await flush();

    expect(root.querySelector('[data-testid="ai-text"]')!.textContent).toContain('AI is reading the case');
    expect(root.querySelector('[data-testid="ai-source"]')).toBeNull();
    expect(root.querySelector('[data-testid="ai-line"]')!.getAttribute('aria-live')).toBe('polite');
  });

  it.each([
    ['local', "Read by the iPath server's own AI"],
    ['cloud', 'Read by a cloud AI.'],
  ])('Found_ShowsWhatWasFound_AndWhichKindOfProviderRead_%s', async (source, text) => {
    const root = mount(WizardAiLine, { line: { kind: 'found', found: { site: true, form: true, answers: 4 } }, source });
    await flush();

    expect(root.querySelector('[data-testid="ai-text"]')!.textContent).toContain('AI suggests: body site, questionnaire, 4 answers');
    expect(root.querySelector('[data-testid="ai-source"]')!.textContent).toContain(text);
  });

  it('Failed_OffersTryAgainOnce', async () => {
    const root = mount(WizardAiLine, { line: { kind: 'failed', canRetry: true }, source: null });
    await flush();
    expect(root.querySelector('[data-testid="ai-text"]')!.textContent).toContain('No AI suggestions this time');
    expect(root.querySelector('[data-testid="ai-again"]')).not.toBeNull();

    const spent = mount(WizardAiLine, { line: { kind: 'failed', canRetry: false }, source: null });
    await flush();
    expect(spent.querySelector('[data-testid="ai-again"]')).toBeNull();
  });
});
