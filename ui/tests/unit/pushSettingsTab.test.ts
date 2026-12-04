// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import SystemPushTab from '../../src/admin/SystemPushTab.vue';
import type { PushSettings } from '../../src/api/push';

// PUSH1: the push block of Administration > System. The key is write-only: sent when entered, never read back, and gone from the page after the save. The block says plainly that
// push works only with an app built with the google-services.json of the same Firebase project. (The 2FA gate is its own tested component; here it lets the form through.)
vi.mock('../../src/account/stepUp', () => ({ gateTwoFactor: () => Promise.resolve('open'), ensureTwoFactor: () => Promise.resolve(true) }));

const KEY = JSON.stringify({ type: 'service_account', client_email: 'a@b.example', private_key: '-----BEGIN PRIVATE KEY-----\nFAKE\n-----END PRIVATE KEY-----' });
let current: PushSettings;
const puts: Record<string, unknown>[] = [];

vi.stubGlobal('fetch', (_input: string, init?: RequestInit) => {
  if (init?.method === 'PUT') {
    const body = JSON.parse(String(init.body)) as Record<string, unknown>;
    puts.push(body);
    current = { ...current, enabled: body.enabled as boolean, projectId: body.projectId as string | null, keySet: current.keySet || body.serviceAccountKey !== null, state: 'On', version: '2' };
  }

  return Promise.resolve(new Response(JSON.stringify(current), { status: 200, headers: { 'Content-Type': 'application/json' } }));
});

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 12; i++) await nextTick();
};

function mount() {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(SystemPushTab);
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).mount(root);
  mounted.push({ app, root });
  return root;
}

afterEach(() => {
  for (const { app } of mounted.splice(0)) app.unmount();
  document.body.innerHTML = '';
  puts.length = 0;
});

const off = (): PushSettings => ({ enabled: false, projectId: null, projectIdSource: 'None', keySet: false, keySetOn: null, keySource: 'None', state: 'Off', version: '1' });

describe('the push block of the system settings', () => {
  it('Opens_Off_SaysWhichAppItNeeds_AndShowsNoKey', async () => {
    current = off();
    const root = mount();
    await flush();

    expect(root.querySelector('[data-testid="push-state"]')!.textContent).toBe('Off');
    expect(root.querySelector('[data-testid="push-appnote"]')!.textContent).toBe(
      "Push only works with an app that was built with the google-services.json of the same Firebase project. The published iPath app carries the iPath project's file, so an installation that uses the published app needs that project's key.",
    );
    expect(root.querySelector('[data-testid="push-key-state"]')!.textContent).toBe('not set');
    expect((root.querySelector('[data-testid="push-save"]') as HTMLButtonElement).disabled).toBe(true);
  });

  it('Save_SendsTheKeyOnce_ThenThePageHoldsOnlySetNotSet', async () => {
    current = off();
    const root = mount();
    await flush();

    const project = root.querySelector('[data-testid="push-project-id"]') as HTMLInputElement;
    project.value = 'my-project-1a2b3';
    project.dispatchEvent(new Event('input'));
    const box = root.querySelector('[data-testid="push-key"]') as HTMLTextAreaElement;
    box.value = KEY;
    box.dispatchEvent(new Event('input'));
    (root.querySelector('[data-testid="push-enabled"] input, [data-testid="push-enabled"]') as HTMLElement).click();
    await flush();
    (root.querySelector('[data-testid="push-save"]') as HTMLButtonElement).click();
    await flush();

    expect(puts).toHaveLength(1);
    expect(puts[0]).toMatchObject({ version: '1', projectId: 'my-project-1a2b3', serviceAccountKey: KEY, clearKey: false });
    expect(root.querySelector('[data-testid="push-state"]')!.textContent).toContain('On');
    expect(root.querySelector('[data-testid="push-key-state"]')!.textContent).toContain('set');
    expect(root.querySelector('[data-testid="push-key"]')).toBeNull();
    expect(root.innerHTML).not.toContain('FAKE');
  });
});
