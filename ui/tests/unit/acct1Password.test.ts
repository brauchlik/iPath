// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import { mapFailure, validateChange } from '../../src/account/changePassword';
import type { ApiFailure } from '../../src/api/http';

const changePassword = vi.fn();
vi.mock('../../src/api/account', () => ({
  getPasswordRules: () => Promise.resolve({ ok: true, status: 200, data: [{ rule: 'length', min: 10 }, { rule: 'digit' }] }),
  changePassword: (current: string, next: string) => changePassword(current, next),
}));

const { default: ChangePasswordBlock } = await import('../../src/components/ChangePasswordBlock.vue');

const rules = [{ rule: 'length', min: 10 }, { rule: 'digit', min: null }];
const failure = (status: number, code: string | null): ApiFailure => ({ ok: false, status, code, errors: {} });

describe('validateChange', () => {
  it('validateChange_EachMissingOrWrongPart_NamesTheFieldAndTheMessage', () => {
    expect(validateChange({ current: '', next: 'Longenough1', repeat: 'Longenough1' }, rules)).toEqual({ field: 'current', key: 'security.password.currentRequired' });
    expect(validateChange({ current: 'old', next: '', repeat: '' }, rules)).toEqual({ field: 'new', key: 'error.Account.PasswordRequired' });
    expect(validateChange({ current: 'old', next: 'short1', repeat: 'short1' }, rules)).toEqual({ field: 'new', key: 'error.Account.WeakPassword' });
    expect(validateChange({ current: 'old', next: 'Longenough1', repeat: 'Longenough2' }, rules)).toEqual({ field: 'repeat', key: 'security.password.mismatch' });
    expect(validateChange({ current: 'old', next: 'Longenough1', repeat: 'Longenough1' }, rules)).toBeNull();
  });

  it('validateChange_RulesNotLoaded_LeavesTheJudgementToTheServer', () => {
    expect(validateChange({ current: 'old', next: 'x', repeat: 'x' }, null)).toBeNull();
  });
});

describe('mapFailure', () => {
  it('mapFailure_WrongCurrentPassword_IsShownAtTheCurrentPasswordField', () => {
    expect(mapFailure(failure(400, 'Account.PasswordMismatch'))).toEqual({ field: 'current', key: 'error.Account.PasswordMismatch' });
  });

  it('mapFailure_WeakNewPassword_IsShownAtTheNewPasswordField', () => {
    expect(mapFailure(failure(400, 'Account.WeakPassword'))).toEqual({ field: 'new', key: 'error.Account.WeakPassword' });
  });

  it('mapFailure_AccountWithoutAPassword_IsOneMessageAboveTheForm', () => {
    expect(mapFailure(failure(409, 'Account.NoPassword'))).toEqual({ field: 'form', key: 'error.Account.NoPassword' });
  });

  it('mapFailure_LockedOutThrottledReadOnlyOrNetwork_IsOneMessageAboveTheForm', () => {
    expect(mapFailure(failure(403, 'Account.LockedOut'))).toEqual({ field: 'form', key: 'error.Account.LockedOut' });
    expect(mapFailure(failure(429, null))).toEqual({ field: 'form', key: 'common.error.tooManyRequests' });
    expect(mapFailure(failure(503, 'System.ReadOnly'))).toEqual({ field: 'form', key: 'error.System.ReadOnly' });
    expect(mapFailure(failure(0, null))).toEqual({ field: 'form', key: 'common.error.network' });
  });
});

const mounted: { app: App; root: HTMLElement }[] = [];
beforeEach(() => changePassword.mockReset());
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  document.body.innerHTML = '';
});

async function render() {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } });
  const app = createApp(ChangePasswordBlock);
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await vi.waitFor(() => expect(root.querySelector('[data-rule="length"]')).not.toBeNull());
  return root;
}

const type = async (root: HTMLElement, selector: string, value: string) => {
  const input = root.querySelector<HTMLInputElement>(selector)!;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  await nextTick();
};

async function submit(root: HTMLElement, current: string, next: string, repeat: string) {
  await type(root, '#cp-current', current);
  await type(root, '#cp-new', next);
  await type(root, '#cp-repeat', repeat);
  root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
  await nextTick();
  await nextTick();
}

describe('ChangePasswordBlock', () => {
  it('layout_CurrentNewConfirm_ThenTheRulesUnderBoth_ThenTheNoteAndTheButton', async () => {
    const root = await render();

    const order = ['#cp-current', '#cp-new', '#cp-repeat', '#cp-new-rules', '.hint', '[data-testid="security-password-submit"]'].map((sel) => root.querySelector(sel)!);
    expect(order.every(Boolean)).toBe(true);
    for (let i = 1; i < order.length; i++) {
      expect(order[i - 1]!.compareDocumentPosition(order[i]!) & Node.DOCUMENT_POSITION_FOLLOWING, `element ${i} follows element ${i - 1}`).toBeTruthy();
    }
    expect(root.querySelectorAll('.rules')).toHaveLength(1);
    expect(root.querySelector('#cp-new')!.getAttribute('aria-describedby')).toBe('cp-new-rules');
    expect(root.querySelector('label[for="cp-repeat"]')!.textContent).toBe('Confirm password');
  });

  it('submit_AllPartsGood_SendsBothPasswords_ClearsTheFields_AndSaysWhatHappensToOtherSessions', async () => {
    changePassword.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await render();

    await submit(root, 'Old-password-1', 'Brand-new-pass-2', 'Brand-new-pass-2');

    expect(changePassword).toHaveBeenCalledExactlyOnceWith('Old-password-1', 'Brand-new-pass-2');
    expect(root.querySelector('[data-testid="security-password-done"]')?.textContent).toContain('password was changed');
    expect(root.querySelector<HTMLInputElement>('#cp-current')!.value).toBe('');
    expect(root.querySelector<HTMLInputElement>('#cp-new')!.value).toBe('');
    expect(root.querySelector<HTMLInputElement>('#cp-repeat')!.value).toBe('');
    expect(root.textContent).toContain('other browser sign-ins end');
  });

  it('submit_RepeatDiffers_DoesNotCallTheServer', async () => {
    const root = await render();

    await submit(root, 'Old-password-1', 'Brand-new-pass-2', 'Brand-new-pass-3');

    expect(changePassword).not.toHaveBeenCalled();
    expect(root.querySelector('#cp-repeat-error')?.textContent).toContain('not the same');
  });

  it('submit_ServerSaysWrongCurrentPassword_ShowsItAtThatField_AndEmptiesAllThreeFields', async () => {
    changePassword.mockResolvedValue({ ok: false, status: 400, code: 'Account.PasswordMismatch', errors: {} });
    const root = await render();

    await submit(root, 'Wrong-old-1', 'Brand-new-pass-2', 'Brand-new-pass-2');

    expect(root.querySelector('#cp-current-error')?.textContent).toBe('The password is wrong.');
    for (const id of ['#cp-current', '#cp-new', '#cp-repeat']) expect(root.querySelector<HTMLInputElement>(id)!.value).toBe('');
    expect(root.querySelector('[data-testid="security-password-done"]')).toBeNull();
  });

  it('submit_ServerSaysLockedOut_ShowsOneMessageAboveTheForm', async () => {
    changePassword.mockResolvedValue({ ok: false, status: 403, code: 'Account.LockedOut', errors: {} });
    const root = await render();

    await submit(root, 'Old-password-1', 'Brand-new-pass-2', 'Brand-new-pass-2');

    expect(root.querySelector('[data-testid="security-password-error"]')?.textContent).toContain('Too many failed attempts');
  });
});
