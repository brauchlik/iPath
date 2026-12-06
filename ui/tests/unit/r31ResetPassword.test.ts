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

const resetPassword = vi.fn();
const link = { userId: '0b2a3f6e-1d1c-4b8e-9d6f-2f1d3a4b5c6d', token: 'secret-token' };
let taken: typeof link | null = link;
vi.mock('../../src/api/account', () => ({
  resetPassword: (body: unknown) => resetPassword(body),
  getPasswordRules: () => Promise.resolve({ ok: true, status: 200, data: [{ rule: 'length', min: 10 }] }),
}));
vi.mock('../../src/account/linkFragment', () => ({ consumeLinkParams: () => { const t = taken; taken = null; return t; } }));
vi.mock('../../src/components/PublicLayout.vue', () => ({ default: defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) }) }));

const { default: ResetPasswordPage } = await import('../../src/pages/ResetPasswordPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
beforeEach(() => {
  resetPassword.mockReset();
  taken = link;
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

async function render() {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } });
  const app = createApp(ResetPasswordPage);
  app.component('RouterLink', defineComponent({ props: { to: { type: String, default: '' } }, setup: (props, { slots }) => () => h('a', { href: String(props.to) }, slots.default?.()) }));
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await nextTick();
  return root;
}

async function submit(root: HTMLElement, password: string, repeat = password) {
  const input = root.querySelector<HTMLInputElement>('#rp-password')!;
  input.value = password;
  input.dispatchEvent(new Event('input'));
  const again = root.querySelector<HTMLInputElement>('#rp-repeat')!;
  again.value = repeat;
  again.dispatchEvent(new Event('input'));
  root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
  await vi.waitFor(() => expect(root.querySelector('[data-testid^="reset-"]') ?? root.querySelector('.err, [id$="-error"]') ?? (resetPassword.mock.calls.length ? root : null)).not.toBeNull());
  await nextTick();
  await nextTick();
}

describe('ResetPasswordPage', () => {
  it('mount_NoLinkInTheAddress_ShowsTheIncompleteLinkPage', async () => {
    taken = null;

    const root = await render();

    expect(root.querySelector('[data-testid="reset-incomplete"]')).not.toBeNull();
    expect(root.querySelector('a[href="/account/forgot-password"]')).not.toBeNull();
  });

  it('submit_ValidLink_SendsTheLinkAndThePasswordThenOffersSignIn', async () => {
    resetPassword.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await render();

    await submit(root, 'Correct-horse-1');

    expect(resetPassword).toHaveBeenCalledWith({ ...link, newPassword: 'Correct-horse-1' });
    expect(root.querySelector('[data-testid="reset-done"] a[href="/login"]')).not.toBeNull();
    expect(root.innerHTML).not.toContain(link.token);
  });

  it('submit_ExpiredLink_ShowsTheInvalidLinkPage', async () => {
    resetPassword.mockResolvedValue({ ok: false, status: 400, code: 'Account.InvalidToken', errors: {} });
    const root = await render();

    await submit(root, 'Correct-horse-1');

    expect(root.querySelector('[data-testid="reset-invalid"]')?.textContent).toContain(en['account.reset.invalidText']);
  });

  it('submit_TooShortPassword_IsRefusedBeforeTheCall', async () => {
    const root = await render();
    await vi.waitFor(() => expect(root.querySelector('#rp-password-rules')).not.toBeNull());

    const input = root.querySelector<HTMLInputElement>('#rp-password')!;
    input.value = 'short';
    input.dispatchEvent(new Event('input'));
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await nextTick();
    await nextTick();

    expect(resetPassword).not.toHaveBeenCalled();
    expect(root.textContent).toContain(en['error.Account.WeakPassword']);
  });

  it('submit_RepeatDiffers_IsRefusedBeforeTheCallAndSaidAtTheRepeatField', async () => {
    const root = await render();

    await submit(root, 'Correct-horse-1', 'Correct-horse-2');

    expect(resetPassword).not.toHaveBeenCalled();
    expect(root.querySelector('#rp-repeat-error')?.textContent).toBe(en['account.password.mismatch']);
    expect(document.activeElement?.id).toBe('rp-repeat');
  });

  it('submit_RepeatEmpty_IsRefusedBeforeTheCall', async () => {
    const root = await render();

    await submit(root, 'Correct-horse-1', '');

    expect(resetPassword).not.toHaveBeenCalled();
    expect(root.querySelector('#rp-repeat-error')).not.toBeNull();
  });

  it('mount_FormShowsTheRepeatFieldWithOneEyeForTheTwoFields', async () => {
    const root = await render();

    expect(root.querySelector('#rp-repeat')?.getAttribute('autocomplete')).toBe('new-password');
    expect(root.querySelectorAll('button.eye')).toHaveLength(1);
    expect(root.querySelector('label[for="rp-repeat"]')?.textContent).toBe(en['account.password.repeat']);
  });
});
