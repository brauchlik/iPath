// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import EmailSettingsTab from '../../src/admin/EmailSettingsTab.vue';
import EmailSuspendedList from '../../src/admin/EmailSuspendedList.vue';
import EmailTestCard from '../../src/admin/EmailTestCard.vue';
import type { MailEffective, MailSettings } from '../../src/api/mail';

// E1: the Sending settings send ONE request per Save with the version of the read; the password is write-only (the page never holds the
// stored one, sends a typed one once, and clears the field after the save); the test mail names no recipient; Restore asks the server.
type Call = { url: string; method: string; body: Record<string, unknown> | null };
const calls: Call[] = [];
let answers: { status: number; body: unknown }[] = [];

vi.stubGlobal('fetch', (input: string, init?: RequestInit) => {
  calls.push({ url: String(input), method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null });
  const { status, body } = answers.shift() ?? { status: 200, body: {} };
  return Promise.resolve(new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': status < 300 ? 'application/json' : 'application/problem+json' } }));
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
  answers = [];
});

const effective = (over: Partial<MailEffective> = {}): MailEffective => ({
  source: 'Settings', host: 'smtp.example.test', port: 587, security: 'StartTls', userName: 'mailer', fromAddress: 'noreply@example.test', fromName: 'iPath', replyTo: null,
  passwordSet: true, ...over,
});

const settings = (over: Partial<MailSettings> = {}): MailSettings => ({
  host: 'smtp.example.test', port: 587, security: 'StartTls', userName: 'mailer', fromAddress: 'noreply@example.test', fromName: 'iPath', replyTo: null,
  passwordSet: true, passwordSetOn: '2026-11-02T09:00:00Z', passwordUnreadable: false, source: 'Settings', effective: effective(), serverConfiguration: null, sendingPaused: false, sendingPausedOn: null,
  sendingPausedBy: null, version: '639000000000', ...over,
});

function type(root: HTMLElement, selector: string, value: string) {
  const field = root.querySelector<HTMLInputElement>(selector)!;
  field.value = value;
  field.dispatchEvent(new Event('input'));
}

const click = async (root: HTMLElement, selector: string) => {
  root.querySelector<HTMLButtonElement>(selector)!.click();
  await flush();
};

describe('EmailSettingsTab', () => {
  it('Render_PasswordStored_ShowsOnlySetAndTheDate_NeverAFieldWithTheValue', async () => {
    const root = mount(EmailSettingsTab, { settings: settings() });
    await flush();

    expect(root.querySelector('[data-testid="mail-password-state"]')!.textContent).toContain('set');
    expect(root.querySelector('[data-testid="mail-password"]')).toBeNull();
    expect(root.querySelectorAll('input[type="password"]').length).toBe(0);
  });

  it('Save_OneFieldChanged_SendsOneRequestWithTheVersionAndNoPassword', async () => {
    const saved: unknown[] = [];
    answers = [{ status: 200, body: settings({ fromName: 'Pathology', version: '639000000001' }) }];
    const root = mount(EmailSettingsTab, { settings: settings(), onSaved: (v: unknown) => saved.push(v) });
    type(root, '[data-testid="mail-from-name"]', 'Pathology');
    await flush();

    await click(root, '[data-testid="mail-settings-save"]');

    expect(calls).toHaveLength(1);
    expect(calls[0]!).toMatchObject({ url: '/api/admin/mail/settings', method: 'PUT' });
    expect(calls[0]!.body).toMatchObject({
      version: '639000000000', host: 'smtp.example.test', port: 587, security: 'StartTls', userName: 'mailer', fromAddress: 'noreply@example.test',
      fromName: 'Pathology', replyTo: null, password: null, clearPassword: false,
    });
    expect(saved).toHaveLength(1);
  });

  it('Save_NewPassword_SendsItOnceAndEmptiesTheField', async () => {
    answers = [{ status: 200, body: settings({ passwordSetOn: '2026-11-13T09:00:00Z', version: '639000000002' }) }];
    const root = mount(EmailSettingsTab, { settings: settings() });
    await click(root, '[data-testid="mail-password-replace"]');
    type(root, '[data-testid="mail-password"]', 'Fake-Typed-Secret-1!');
    await flush();

    await click(root, '[data-testid="mail-settings-save"]');

    expect(calls[0]!.body).toMatchObject({ password: 'Fake-Typed-Secret-1!', clearPassword: false });
    expect(root.querySelector('[data-testid="mail-password"]')).toBeNull();
    expect(root.textContent).not.toContain('Fake-Typed-Secret-1!');
    expect(root.querySelector<HTMLInputElement>('input[type="password"]')).toBeNull();
  });

  it('Save_PasswordRemoved_SendsClearAndNoPasswordText', async () => {
    answers = [{ status: 200, body: settings({ passwordSet: false, passwordSetOn: null, version: '639000000003' }) }];
    const root = mount(EmailSettingsTab, { settings: settings() });
    await click(root, '[data-testid="mail-password-clear"]');

    await click(root, '[data-testid="mail-settings-save"]');

    expect(calls[0]!.body).toMatchObject({ password: null, clearPassword: true });
  });

  it('Save_HostLeftBlank_SendsNoPortAndNoSecurity_SoTheServerUsesItsConfiguration', async () => {
    answers = [{ status: 200, body: settings({ host: null, port: null, security: null, fromAddress: null, userName: null }) }];
    const root = mount(EmailSettingsTab, { settings: settings({ passwordSet: false, passwordSetOn: null }) });
    type(root, '[data-testid="mail-host"]', '');
    type(root, '[data-testid="mail-from-address"]', '');
    type(root, '[data-testid="mail-user"]', '');
    await flush();

    await click(root, '[data-testid="mail-settings-save"]');

    expect(calls[0]!.body).toMatchObject({ host: null, port: null, security: null, fromAddress: null, userName: null });
  });

  it('Save_ServerChangedWhilePasswordStored_AsksForThePasswordAndSendsNothing', async () => {
    const root = mount(EmailSettingsTab, { settings: settings() });
    type(root, '[data-testid="mail-host"]', 'smtp.other.example');
    await flush();

    expect(root.querySelector('[data-testid="mail-password"]')).not.toBeNull();
    await click(root, '[data-testid="mail-settings-save"]');

    expect(calls).toHaveLength(0);
    expect(root.querySelector('[data-testid="mail-settings-message"]')!.textContent).toContain('enter the password again');
  });

  it('Save_ServerChangedWithANewPassword_IsSent', async () => {
    answers = [{ status: 200, body: settings({ host: 'smtp.other.example', version: '639000000004' }) }];
    const root = mount(EmailSettingsTab, { settings: settings() });
    type(root, '[data-testid="mail-host"]', 'smtp.other.example');
    await flush();
    type(root, '[data-testid="mail-password"]', 'Fake-Typed-Secret-1!');
    await flush();

    await click(root, '[data-testid="mail-settings-save"]');

    expect(calls[0]!.body).toMatchObject({ host: 'smtp.other.example', password: 'Fake-Typed-Secret-1!' });
  });

  it('Save_StaleVersion_SaysSomeoneElseChangedIt', async () => {
    answers = [{ status: 409, body: { title: 'Conflict', status: 409, code: 'Conflict.Concurrency' } }];
    const root = mount(EmailSettingsTab, { settings: settings() });
    type(root, '[data-testid="mail-from-name"]', 'Other');
    await flush();

    await click(root, '[data-testid="mail-settings-save"]');

    const message = root.querySelector('[data-testid="mail-settings-message"]')!;
    expect(message.textContent).toBe((en as Record<string, string>)["error.Conflict.Concurrency"]);
  });

  it('Render_PasswordCannotBeReadAnyMore_AsksToEnterItAgain', async () => {
    const root = mount(EmailSettingsTab, { settings: settings({ passwordUnreadable: true, source: 'None' }) });
    await flush();

    expect(root.querySelector('[data-testid="mail-password-state"]')!.textContent).toContain('enter it again');
  });
});

describe('EmailTestCard', () => {
  it('Send_ThroughTheButton_NamesNoRecipientAndShowsWhereItWent', async () => {
    answers = [{ status: 200, body: { sentTo: 'alex.test@example.org', milliseconds: 90 } }];
    const root = mount(EmailTestCard, {});
    const text = root.querySelector<HTMLTextAreaElement>('[data-testid="mail-test-text"]')!;
    text.value = 'Hello';
    text.dispatchEvent(new Event('input'));
    await flush();

    await click(root, '[data-testid="mail-test-send"]');

    expect(calls[0]!).toMatchObject({ url: '/api/admin/mail/test', method: 'POST', body: { message: 'Hello' } });
    expect(Object.keys(calls[0]!.body!)).toEqual(['message']);
    expect(root.querySelector('[data-testid="mail-test-result"]')!.textContent).toContain('alex.test@example.org');
  });

  it('Send_ServerSaysNotConfigured_SaysSo', async () => {
    answers = [{ status: 409, body: { title: 'Conflict', status: 409, code: 'Mail.NotConfigured' } }];
    const root = mount(EmailTestCard, {});

    await click(root, '[data-testid="mail-test-send"]');

    expect(root.querySelector('[data-testid="mail-test-result"]')!.textContent).toBe('No outgoing mail server is set up.');
  });
});

describe('EmailSuspendedList', () => {
  it('Restore_Clicked_AsksTheServerAndLoadsTheListAgain', async () => {
    const user = { userId: 'u1', userName: 'dr.amoah', address: 'old@hospital.example', since: '2026-11-06T13:58:00Z' };
    const page = (items: unknown[]) => ({ items, page: 1, pageSize: 50, totalCount: items.length });
    answers = [{ status: 200, body: page([user]) }, { status: 204, body: null }, { status: 200, body: page([]) }];
    const changed: unknown[] = [];
    const root = mount(EmailSuspendedList, { onChanged: () => changed.push(1) });
    await flush();
    expect(root.querySelector('[data-testid="mail-suspended-table"]')!.textContent).toContain('old@hospital.example');

    await click(root, '[data-testid="mail-restore"]');
    await flush();

    expect(calls.map((c) => `${c.method} ${c.url}`)).toEqual(['GET /api/admin/mail/suspended?page=1&pageSize=50', 'POST /api/admin/mail/suspended/u1/restore', 'GET /api/admin/mail/suspended?page=1&pageSize=50']);
    expect(root.querySelector('[data-testid="mail-suspended-none"]')).not.toBeNull();
    expect(changed).toHaveLength(1);
  });
});
