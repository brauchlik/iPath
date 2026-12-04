// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

const me = ref<{ account: { userName: string; email: string; roles: string[]; hasPassword: boolean } } | null>(null);
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me }) }));
const stub = (testid: string) => ({ render: () => h('div', { 'data-testid': testid }) });
vi.mock('../../src/components/AppShell.vue', () => ({ default: { render(this: { $slots: { default?: () => unknown[] } }) { return h('div', this.$slots.default?.() as never); } } }));
vi.mock('../../src/components/ChangePasswordBlock.vue', () => ({ default: stub('stub-change-password') }));
vi.mock('../../src/components/OwnApiTokensBlock.vue', () => ({ default: stub('stub-tokens') }));
vi.mock('../../src/components/TwoFactorBlock.vue', () => ({ default: stub('stub-two-factor') }));

const { default: SecurityPage } = await import('../../src/pages/SecurityPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

function render(account: { roles: string[]; hasPassword: boolean }) {
  me.value = { account: { userName: 'anna', email: 'anna@example.org', ...account } };
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(SecurityPage);
  app.use(createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } })).component('RouterLink', { render(this: { $slots: { default?: () => unknown[] } }) { return h('a', this.$slots.default?.() as never); } }).mount(root);
  mounted.push({ app, root });
  return root;
}

describe('SecurityPage', () => {
  it('render_AccountWithAPassword_ShowsTheForm', () => {
    const root = render({ roles: ['User'], hasPassword: true });

    expect(root.querySelector('[data-testid="stub-change-password"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="security-nopassword"]')).toBeNull();
    expect(root.querySelector('[data-testid="stub-two-factor"]')).toBeNull();
  });

  it('render_AccountWithoutAPassword_ShowsASentenceAboutForgotPasswordInsteadOfTheForm', () => {
    const root = render({ roles: ['Admin'], hasPassword: false });

    expect(root.querySelector('[data-testid="stub-change-password"]')).toBeNull();
    expect(root.querySelector('[data-testid="security-nopassword"]')?.textContent).toContain('forgot password');
    expect(root.querySelector('[data-testid="stub-two-factor"]')).not.toBeNull();
  });
});
