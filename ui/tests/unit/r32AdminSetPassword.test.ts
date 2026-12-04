// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

const setUserPassword = vi.fn();
// ADMIN2FA2: the 2FA check on opening; here the session is verified (the three states are in admin2faGate.test.ts).
vi.mock('../../src/account/stepUp', () => ({ ensureTwoFactor: () => Promise.resolve(true) }));
vi.mock('../../src/api/admin', () => ({ setUserPassword: (id: string, password: string) => setUserPassword(id, password) }));
vi.mock('../../src/api/account', () => ({
  getPasswordRules: () => Promise.resolve({ ok: true, status: 200, data: [{ rule: 'length', min: 10 }, { rule: 'digit' }] }),
}));

const { default: AdminSetPassword } = await import('../../src/admin/AdminSetPassword.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const results: [boolean, string][] = [];
beforeEach(() => {
  HTMLDialogElement.prototype.showModal = function showModal() { this.setAttribute('open', ''); };
  HTMLDialogElement.prototype.close = function close() { this.removeAttribute('open'); };
  setUserPassword.mockReset();
  results.length = 0;
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  document.body.innerHTML = '';
});

async function render(roles: string[] = ['User']) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } });
  const props = { userId: 'u-1', name: 'Anna Muster', target: { roles }, onResult: (ok: boolean, text: string) => results.push([ok, text]) };
  const app = createApp(AdminSetPassword, props);
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await vi.waitFor(() => expect(root.querySelector('[data-testid="set-password"]')).not.toBeNull());
  return root;
}

const type = async (root: HTMLElement, selector: string, value: string) => {
  const input = root.querySelector<HTMLInputElement>(selector)!;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  await nextTick();
};

async function fill(root: HTMLElement, first: string, second: string) {
  root.querySelector<HTMLButtonElement>('[data-testid="set-password-open"]')?.click();
  await vi.waitFor(() => expect(root.querySelector('#sp-password')).not.toBeNull());
  await type(root, '#sp-password', first);
  await type(root, '#sp-repeat', second);
  root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
  await nextTick();
}

describe('AdminSetPassword', () => {
  it('render_TargetIsASystemAdmin_ShowsNothing', async () => {
    const root = document.createElement('div');
    document.body.append(root);
    const props = { userId: 'u-2', name: 'Boss', target: { roles: ['User', 'Admin'] } };
    const app = createApp(AdminSetPassword, props);
    app.use(createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } })).mount(root);
    mounted.push({ app, root });
    await nextTick();

    expect(root.querySelector('[data-testid="set-password"]')).toBeNull();
    expect(root.textContent).not.toContain('Set password');
  });

  it('open_PlainUser_ShowsTwoNewPasswordFieldsWithTheRuleHints', async () => {
    const root = await render();

    root.querySelector<HTMLButtonElement>('[data-testid="set-password-open"]')!.click();
    await vi.waitFor(() => expect(root.querySelector('#sp-password')).not.toBeNull());

    for (const id of ['#sp-password', '#sp-repeat']) {
      const input = root.querySelector<HTMLInputElement>(id)!;
      expect(input.autocomplete).toBe('new-password');
      expect(input.type).toBe('password');
    }
    await vi.waitFor(() => expect(root.querySelectorAll('[data-rule]').length).toBe(2));
    expect(root.querySelectorAll('.eye').length).toBe(2);
  });

  it('submit_PasswordsDiffer_ShowsTheMismatchAndCallsNothing', async () => {
    const root = await render();

    await fill(root, 'Long-enough-1', 'Long-enough-2');

    expect(root.querySelector('[data-testid="set-password-error"]')!.textContent).toBe(en['admin.user.setPw.mismatch']);
    expect(root.querySelector('[data-testid="confirm-ok"]')).toBeNull();
    expect(setUserPassword).not.toHaveBeenCalled();
  });

  it('submit_BreaksARule_ShowsTheWeakPasswordTextAndCallsNothing', async () => {
    const root = await render();
    await vi.waitFor(() => expect(setUserPassword).not.toHaveBeenCalled());

    await vi.waitFor(async () => {
      await fill(root, 'short', 'short');
      expect(root.querySelector('[data-testid="set-password-error"]')!.textContent).toBe(en['error.Account.WeakPassword']);
    });
    expect(setUserPassword).not.toHaveBeenCalled();
  });

  it('submit_Valid_AsksWithTheNameThenSendsOnceAndClearsTheFields', async () => {
    setUserPassword.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await render();

    await fill(root, 'Long-enough-1', 'Long-enough-1');
    expect(root.querySelector('[data-testid="confirm-message"]')!.textContent).toBe('Set a new password for Anna Muster? Their other sign-ins will end.');
    expect(setUserPassword).not.toHaveBeenCalled();
    root.querySelector<HTMLButtonElement>('[data-testid="confirm-ok"]')!.click();
    await vi.waitFor(() => expect(results).toHaveLength(1));

    expect(setUserPassword).toHaveBeenCalledExactlyOnceWith('u-1', 'Long-enough-1');
    expect(results[0]).toEqual([true, en['admin.user.setPw.done']]);
    expect(en['admin.user.setPw.done']).not.toContain('Long-enough');
    expect(root.querySelector('#sp-password')).toBeNull();
    expect(root.textContent).not.toContain('Long-enough');
  });

  it('submit_ServerRefuses_ShowsTheCodeTextAndClearsBothFields', async () => {
    setUserPassword.mockResolvedValue({ ok: false, status: 409, code: 'Account.PasswordSetBanned' });
    const root = await render();

    await fill(root, 'Long-enough-1', 'Long-enough-1');
    root.querySelector<HTMLButtonElement>('[data-testid="confirm-ok"]')!.click();
    await vi.waitFor(() => expect(root.querySelector('[data-testid="set-password-error"]')).not.toBeNull());

    expect(root.querySelector('[data-testid="set-password-error"]')!.textContent).toBe(en['error.Account.PasswordSetBanned']);
    expect(root.querySelector<HTMLInputElement>('#sp-password')!.value).toBe('');
    expect(root.querySelector<HTMLInputElement>('#sp-repeat')!.value).toBe('');
    expect(results).toHaveLength(0);
  });
});
