// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file */
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

const forgotPassword = vi.fn();
vi.mock('../../src/api/account', () => ({ forgotPassword: (email: string) => forgotPassword(email) }));
vi.mock('../../src/components/PublicLayout.vue', () => ({ default: defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) }) }));

const { default: ForgotPasswordPage } = await import('../../src/pages/ForgotPasswordPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
beforeEach(() => forgotPassword.mockReset());
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

function render() {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } });
  const app = createApp(ForgotPasswordPage);
  app.component('RouterLink', defineComponent({ props: { to: { type: String, default: '' } }, setup: (props, { slots }) => () => h('a', { href: String(props.to) }, slots.default?.()) }));
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  return root;
}

async function submit(root: HTMLElement, email: string) {
  const input = root.querySelector<HTMLInputElement>('#fp-email')!;
  input.value = email;
  input.dispatchEvent(new Event('input'));
  root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
  await vi.waitFor(() => expect(forgotPassword.mock.calls.length + root.querySelectorAll('[role="alert"], .err').length).toBeGreaterThan(0));
  await nextTick();
}

describe('ForgotPasswordPage', () => {
  it('submit_EmptyAddress_AsksForItAndSendsNothing', async () => {
    const root = render();

    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await nextTick();
    await nextTick();

    expect(forgotPassword).not.toHaveBeenCalled();
    expect(root.textContent).toContain(en['common.field.required']);
  });

  it('submit_Accepted_ShowsTheNeutralTextWhateverTheAddress', async () => {
    forgotPassword.mockResolvedValue({ ok: true, status: 202, data: undefined });
    const root = render();

    await submit(root, ' someone@example.test ');

    expect(forgotPassword).toHaveBeenCalledWith('someone@example.test');
    expect(root.querySelector('[data-testid="forgot-sent"]')?.textContent).toContain(en['account.forgot.sent']);
    expect(root.querySelector('a[href="/login"]')).not.toBeNull();
  });

  it('submit_TooManyRequests_ShowsTheLimitMessageAndNotTheNeutralText', async () => {
    forgotPassword.mockResolvedValue({ ok: false, status: 429, code: null, errors: {} });
    const root = render();

    await submit(root, 'someone@example.test');

    expect(root.querySelector('[data-testid="forgot-sent"]')).toBeNull();
    expect(root.querySelector('[data-testid="notice"]')?.textContent).toContain(en['common.error.tooManyRequests']);
  });

  it('submit_InvalidAddress_ShowsTheFieldError', async () => {
    forgotPassword.mockResolvedValue({ ok: false, status: 400, code: 'Account.InvalidEmail', errors: {} });
    const root = render();

    await submit(root, 'nonsense');

    expect(root.textContent).toContain(en['error.Account.InvalidEmail']);
  });

  it('locales_ForgotAndResetKeys_PresentInGermanAndFrench', async () => {
    const de = (await import('../../src/locales/de.json')).default as Record<string, string>;
    const fr = (await import('../../src/locales/fr.json')).default as Record<string, string>;
    const keys = Object.keys(en).filter((k) => k.startsWith('account.forgot.') || k.startsWith('account.reset.') || k === 'account.login.forgot');

    expect(keys.length).toBeGreaterThan(20);
    for (const key of keys) {
      expect(de[key], key).toBeTruthy();
      expect(fr[key], key).toBeTruthy();
    }
  });
});
