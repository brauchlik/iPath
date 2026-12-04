// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import type { OwnApiTokenRow } from '../../src/api/apiTokens';

const rows: OwnApiTokenRow[] = [
  { id: 't-1', name: 'Upload script', displayPrefix: 'ipt_AbCdEfGh', scopes: ['cases:read', 'comments:write'], createdOn: '2026-11-01T10:00:00Z', createdBy: 'Dr. Admin', expiresOn: '2027-02-01T00:00:00Z', lastUsedOn: null, state: 'Active' },
  { id: 't-2', name: 'Old key', displayPrefix: 'ipt_ZyXwVuTs', scopes: ['cases:read'], createdOn: '2026-01-01T10:00:00Z', createdBy: null, expiresOn: null, lastUsedOn: '2026-11-20T08:30:00Z', state: 'Expired' },
];
const list = vi.fn();
const revoke = vi.fn();
vi.mock('../../src/api/apiTokens', () => ({
  listOwnApiTokens: () => list(),
  revokeOwnApiToken: (id: string) => revoke(id),
}));

const { default: OwnApiTokensBlock } = await import('../../src/components/OwnApiTokensBlock.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
beforeEach(() => {
  HTMLDialogElement.prototype.showModal = function showModal() { this.setAttribute('open', ''); };
  HTMLDialogElement.prototype.close = function close() { this.removeAttribute('open'); };
  list.mockReset();
  revoke.mockReset();
  list.mockResolvedValue({ ok: true, status: 200, data: rows });
});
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
  const app = createApp(OwnApiTokensBlock);
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await vi.waitFor(() => expect(root.querySelector('[data-testid="security-tokens-hint"]')).not.toBeNull());
  return root;
}

describe('OwnApiTokensBlock', () => {
  it('render_ListsNameScopesExpiryLastUsedAndThePrefix_AndSaysToAskAnAdministrator', async () => {
    const root = await render();

    const first = root.querySelectorAll('[data-testid="own-token-row"]')[0]!;
    expect(first.textContent).toContain('Upload script');
    expect(first.textContent).toContain('ipt_AbCdEfGh…');
    expect(first.textContent).toContain('Cases: Read, Comments: Write');
    expect(first.textContent).toContain('Last used: never');
    expect(root.querySelectorAll('[data-testid="own-token-row"]')[1]!.textContent).toContain('no expiry');
    expect(root.querySelector('[data-testid="security-tokens-hint"]')?.textContent).toContain('Ask an administrator');
    expect(root.querySelector('button[data-testid="own-token-create"]')).toBeNull();
  });

  it('render_ATokenAnAdminMade_SaysWho_AndTheRevokeQuestionWarnsThatTheAdminIsTold', async () => {
    const root = await render();

    const [made, own] = root.querySelectorAll('[data-testid="own-token-row"]');
    expect(made!.querySelector('[data-testid="own-token-created-by"]')?.textContent).toBe('Made by Dr. Admin');
    expect(own!.querySelector('[data-testid="own-token-created-by"]')).toBeNull();
    made!.querySelector<HTMLButtonElement>('[data-testid="own-token-revoke"]')!.click();
    await vi.waitFor(() => expect(document.querySelector('[data-testid="confirm-message"]')).not.toBeNull());
    expect(document.querySelector('[data-testid="confirm-message"]')?.textContent).toContain('Dr. Admin is told by e-mail');
  });

  it('render_NoTokens_SaysSo', async () => {
    list.mockResolvedValue({ ok: true, status: 200, data: [] });
    const root = await render();

    expect(root.querySelector('[data-testid="security-tokens-empty"]')).not.toBeNull();
  });

  it('revoke_AfterConfirm_CallsTheServerWithThatTokensId_AndReadsTheListAgain', async () => {
    revoke.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await render();
    list.mockResolvedValue({ ok: true, status: 200, data: [rows[1]] });

    root.querySelectorAll<HTMLButtonElement>('[data-testid="own-token-revoke"]')[0]!.click();
    await vi.waitFor(() => expect(document.querySelector('[data-testid="confirm-ok"]')).not.toBeNull());
    document.querySelector<HTMLButtonElement>('[data-testid="confirm-ok"]')!.click();

    await vi.waitFor(() => expect(root.querySelectorAll('[data-testid="own-token-row"]')).toHaveLength(1));
    expect(revoke).toHaveBeenCalledExactlyOnceWith('t-1');
  });

  it('revoke_Cancelled_DoesNotCallTheServer', async () => {
    const root = await render();

    root.querySelectorAll<HTMLButtonElement>('[data-testid="own-token-revoke"]')[0]!.click();
    await vi.waitFor(() => expect(document.querySelector('[data-testid="confirm-cancel"]')).not.toBeNull());
    document.querySelector<HTMLButtonElement>('[data-testid="confirm-cancel"]')!.click();

    expect(revoke).not.toHaveBeenCalled();
  });

  it('revoke_ServerRefuses_ShowsTheMessageAndKeepsTheList', async () => {
    revoke.mockResolvedValue({ ok: false, status: 503, code: 'System.ReadOnly', errors: {} });
    const root = await render();

    root.querySelectorAll<HTMLButtonElement>('[data-testid="own-token-revoke"]')[0]!.click();
    await vi.waitFor(() => expect(document.querySelector('[data-testid="confirm-ok"]')).not.toBeNull());
    document.querySelector<HTMLButtonElement>('[data-testid="confirm-ok"]')!.click();

    await vi.waitFor(() => expect(root.querySelector('[data-testid="security-tokens-error"]')).not.toBeNull());
    expect(root.querySelectorAll('[data-testid="own-token-row"]')).toHaveLength(2);
  });
});
