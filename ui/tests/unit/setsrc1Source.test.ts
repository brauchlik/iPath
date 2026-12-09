// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import EmailSettingsTab from '../../src/admin/EmailSettingsTab.vue';
import SettingSourceLine from '../../src/admin/SettingSourceLine.vue';
import { mailLines } from '../../src/admin/mailEffective';
import { pushIdle, pushLines, pushSource, signInLines } from '../../src/admin/sourceLines';
import type { PushSettings } from '../../src/api/push';
import type { MailEffective, MailSettings } from '../../src/api/mail';

// SETSRC1: where a setting comes from. The shared line shows the source and the values the server reports, never a secret; the mail tab shows the
// effective values at the top, and asks once before page values replace the server configuration.
type Call = { url: string; method: string; body: Record<string, unknown> | null };
HTMLDialogElement.prototype.showModal = function showModal() { this.setAttribute('open', ''); };
HTMLDialogElement.prototype.close = function close() { this.removeAttribute('open'); this.dispatchEvent(new Event('close')); };
const calls: Call[] = [];
let answers: { status: number; body: unknown }[] = [];

vi.stubGlobal('fetch', (input: string, init?: RequestInit) => {
  calls.push({ url: String(input), method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null });
  const { status, body } = answers.shift() ?? { status: 200, body: {} };
  return Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
});

const type = (root: HTMLElement, selector: string, value: string) => {
  const field = root.querySelector<HTMLInputElement>(selector)!;
  field.value = value;
  field.dispatchEvent(new Event('input'));
};

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 8; i++) await nextTick();
};
const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } });
const t = (key: string, params?: Record<string, unknown>) => i18n.global.t(key, params ?? {});

function mount(component: object, props: Record<string, unknown>) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(component, props);
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  return root;
}

afterEach(() => {
  for (const { app } of mounted.splice(0)) app.unmount();
  document.body.innerHTML = '';
  calls.length = 0;
  answers = [];
});

const effective = (over: Partial<MailEffective> = {}): MailEffective => ({
  source: 'Configuration', host: 'smtp.example.org', port: 587, security: 'StartTls', userName: 'mailer', fromAddress: 'noreply@example.org', fromName: null, replyTo: null,
  passwordSet: true, ...over,
});

const settings = (over: Partial<MailSettings> = {}): MailSettings => ({
  host: null, port: null, security: null, userName: null, fromAddress: null, fromName: null, replyTo: null,
  passwordSet: false, passwordSetOn: null, passwordUnreadable: false, source: 'Configuration', effective: effective(), serverConfiguration: effective(),
  sendingPaused: false, sendingPausedOn: null, sendingPausedBy: null, version: '639000000000', ...over,
});

describe('SettingSourceLine', () => {
  it('Render_EachSource_NamesItAndListsTheValues', () => {
    const cases = [['Configuration', 'In use: Server configuration'], ['Settings', 'In use: Admin page'], ['Mixed', 'In use: Admin page and server configuration'], ['None', 'Not configured']] as const;
    for (const [source, title] of cases) {
      const root = mount(SettingSourceLine, { source, lines: ['a', 'b'], testid: 'x' });
      const text = root.querySelector('[data-testid="x"]')!.textContent!;
      expect(text).toContain(title);
      expect(text).toContain('a · b');
      expect(root.querySelector('[data-testid="x"]')!.getAttribute('data-source')).toBe(source);
    }
  });
});

describe('SettingSourceLine idle', () => {
  it('Render_Idle_SaysWhereTheValuesComeFromNotInUse', () => {
    const root = mount(SettingSourceLine, { source: 'Settings', lines: ['a'], idle: true, testid: 'x' });
    const text = root.querySelector('[data-testid="x"]')!.textContent!;
    expect(text).toContain('Values from: Admin page');
    expect(text).not.toContain('In use');
  });
});

describe('mailLines', () => {
  it('Lines_ShowServerSenderUserAndOnlySetOrNotSetForThePassword', () => {
    const lines = mailLines(t, effective({ passwordSet: true }));
    expect(lines).toEqual(['smtp.example.org:587', 'STARTTLS', 'sender noreply@example.org', 'user mailer', 'password set']);
    expect(mailLines(t, effective({ passwordSet: false, userName: null }))).toContain('no password');
    expect(mailLines(t, effective({ source: 'None', host: null }))).toEqual([]);
  });
});

describe('EmailSettingsTab source', () => {
  it('Render_ServerConfigurationInForce_ShowsItAtTheTopWithItsValues', async () => {
    const root = mount(EmailSettingsTab, { settings: settings() });
    await flush();

    const text = root.querySelector('[data-testid="mail-settings-source"]')!.textContent!;
    expect(text).toContain('In use: Server configuration');
    expect(text).toContain('smtp.example.org:587');
    expect(text).toContain('password set');
  });

  it('Render_NothingConfigured_SaysNotConfigured', async () => {
    const none = effective({ source: 'None', host: null, port: null, security: null, userName: null, fromAddress: null, passwordSet: false });
    const root = mount(EmailSettingsTab, { settings: settings({ source: 'None', effective: none, serverConfiguration: null }) });
    await flush();

    expect(root.querySelector('[data-testid="mail-settings-source"]')!.textContent).toContain('Not configured');
  });

  it('Save_PageValuesWhileTheServerConfigurationIsInForce_AsksFirst_AndSendsOnlyAfterTheConfirm', async () => {
    answers = [{ status: 200, body: settings({ host: 'smtp.page.example.org', source: 'Settings', effective: effective({ source: 'Settings', host: 'smtp.page.example.org' }) }) }];
    const root = mount(EmailSettingsTab, { settings: settings() });
    type(root, '[data-testid="mail-host"]', 'smtp.page.example.org');
    type(root, '[data-testid="mail-port"]', '25');
    type(root, '[data-testid="mail-from-address"]', 'page@example.org');
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="mail-settings-save"]')!.click();
    await flush();
    expect(calls).toHaveLength(0);
    expect(document.body.querySelector('[data-testid="confirm-message"]')!.textContent).toContain('replace the server configuration for this database');
    expect(document.body.querySelector('[data-testid="confirm-message"]')!.textContent).toContain('smtp.example.org:587');

    document.body.querySelector<HTMLButtonElement>('[data-testid="confirm-cancel"]')!.click();
    await flush();
    expect(calls).toHaveLength(0);

    root.querySelector<HTMLButtonElement>('[data-testid="mail-settings-save"]')!.click();
    await flush();
    document.body.querySelector<HTMLButtonElement>('[data-testid="confirm-ok"]')!.click();
    await flush();
    expect(calls).toHaveLength(1);
    expect(calls[0]?.body).toMatchObject({ host: 'smtp.page.example.org' });
  });

  it('Save_PageValuesAlreadyInForce_NoConfirm', async () => {
    const current = settings({ host: 'smtp.page.example.org', port: 25, security: 'Auto', fromAddress: 'page@example.org', source: 'Settings', effective: effective({ source: 'Settings' }) });
    answers = [{ status: 200, body: current }];
    const root = mount(EmailSettingsTab, { settings: current });
    type(root, '[data-testid="mail-from-address"]', 'other@example.org');
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="mail-settings-save"]')!.click();
    await flush();

    expect(document.body.querySelector('[data-testid="confirm-message"]')).toBeNull();
    expect(calls).toHaveLength(1);
  });

  it('UseServerConfiguration_PageValuesStored_EmptiesTheFormAndSendsTheRemovalInOneSave_NoConfirm', async () => {
    const current = settings({ host: 'smtp.page.example.org', port: 25, security: 'Auto', fromAddress: 'page@example.org', passwordSet: true, source: 'Settings', effective: effective({ source: 'Settings' }) });
    answers = [{ status: 200, body: settings() }];
    const root = mount(EmailSettingsTab, { settings: current });
    await flush();

    expect(root.querySelector('[data-testid="mail-fallback-hint"]')!.textContent).toContain('falls back to the server configuration: smtp.example.org:587');
    root.querySelector<HTMLButtonElement>('[data-testid="mail-use-configuration"]')!.click();
    await flush();
    root.querySelector<HTMLButtonElement>('[data-testid="mail-settings-save"]')!.click();
    await flush();

    expect(document.body.querySelector('[data-testid="confirm-message"]')).toBeNull();
    expect(calls).toHaveLength(1);
    expect(calls[0]?.body).toMatchObject({ host: null, fromAddress: null, userName: null, clearPassword: true, password: null });
  });

  it('Render_OnlyAPasswordStoredNoHost_StillShowsTheWayBack', async () => {
    const root = mount(EmailSettingsTab, { settings: settings({ passwordSet: true }) });
    await flush();

    expect(root.querySelector('[data-testid="mail-fallback-hint"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="mail-use-configuration"]')).not.toBeNull();
  });

  it('Render_NothingStored_NoFallbackHint', async () => {
    const root = mount(EmailSettingsTab, { settings: settings() });
    await flush();

    expect(root.querySelector('[data-testid="mail-fallback-hint"]')).toBeNull();
  });
});

describe('sign-in and push lines', () => {
  it('SignInLines_Oidc_ShowAuthorityNameClientIdAndSecretOnlyAsSet', () => {
    const lines = signInLines(t, 'oidc', { source: 'Configuration', active: true, clientId: 'client-1', authority: 'https://idp.example.org', displayName: 'SSO', secretSet: true });
    expect(lines).toEqual(['authority https://idp.example.org', 'name SSO', 'client id client-1', 'secret set']);
    expect(signInLines(t, 'google', { source: 'Settings', active: false, clientId: 'g', authority: null, displayName: null, secretSet: false })).toEqual(['client id g', 'no secret', 'switched off']);
    expect(signInLines(t, 'google', { source: 'None', active: false, clientId: null, authority: null, displayName: null, secretSet: false })).toEqual([]);
  });

  it('PushSource_PageConfigurationMixedOrNone_FromTheTwoValueSources', () => {
    const push = (projectIdSource: PushSettings['projectIdSource'], keySource: PushSettings['keySource']): PushSettings => ({
      enabled: false, projectId: 'p-1', projectIdSource, keySet: false, keySetOn: null, keySource, state: 'Off', version: '1',
    });
    expect(pushSource(push('Configuration', 'Configuration'))).toBe('Configuration');
    expect(pushSource(push('Settings', 'Settings'))).toBe('Settings');
    expect(pushSource(push('Settings', 'Configuration'))).toBe('Mixed');
    expect(pushSource(push('Settings', 'None'))).toBe('Settings');
    expect(pushSource(push('None', 'None'))).toBe('None');
    expect(pushLines(t, push('None', 'None'))).toEqual([]);
  });

  it('PushLines_FollowTheStatusState_OffUnreadableAndOn', () => {
    const push = (state: PushSettings['state']): PushSettings => ({
      enabled: state !== 'Off', projectId: 'p-1', projectIdSource: 'Settings', keySet: true, keySetOn: null, keySource: 'Configuration', state, version: '1',
    });
    expect(pushLines(t, push('Off'))).toEqual(['project p-1', 'key set', 'switched off']);
    expect(pushLines(t, push('KeyUnreadable'))).toEqual(['project p-1', 'key cannot be read']);
    expect(pushLines(t, push('On'))).toEqual(['project p-1', 'key set']);
    expect([pushIdle(push('Off')), pushIdle(push('KeyUnreadable')), pushIdle(push('KeyMissing')), pushIdle(push('On'))]).toEqual([true, true, true, false]);
  });
});
