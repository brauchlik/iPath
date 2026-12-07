// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

const state = vi.hoisted(() => ({ providers: { ok: true, data: [] } as { ok: boolean; data?: unknown[] }, page: { open: true, name: null, generalTerms: null, communityTerms: null } as Record<string, unknown> }));
vi.mock('../../src/api/account', async (original) => ({
  ...(await original<typeof import('../../src/api/account')>()),
  getExternalProviders: async () => state.providers,
}));
vi.mock('vue-router', () => ({ useRoute: () => ({ query: {} }), useRouter: () => ({ push: async () => {} }) }));
vi.mock('../../src/account/useRegistration', () => ({
  useRegistration: () => ({ page: ref(state.page), failed: ref(false), reload: async () => {}, retryIfFailed: async () => {} }),
}));
vi.mock('../../src/account/usePasswordRules', () => ({ usePasswordRules: () => ({ rules: ref(null) }) }));
vi.mock('../../src/components/PublicLayout.vue', () => ({ default: { render(this: { $slots: { default?: () => unknown[] } }) { return h('div', this.$slots.default?.() as never); } } }));

const { default: RegisterPage } = await import('../../src/pages/RegisterPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

async function render() {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(RegisterPage);
  app.use(createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } })).component('RouterLink', { render(this: { $slots: { default?: () => unknown[] } }) { return h('a', this.$slots.default?.() as never); } }).mount(root);
  mounted.push({ app, root });
  await new Promise((resolve) => setTimeout(resolve, 0));
  await nextTick();
  return root;
}

describe('the register page providers', () => {
  it('render_OneProvider_ShowsSignUpButtonAndDivider', async () => {
    state.page = { open: true, name: null, generalTerms: null, communityTerms: null };
    state.providers = { ok: true, data: [{ id: 'google', displayName: 'Google' }] };
    const root = await render();
    expect([...root.querySelectorAll('button.ghost')].map((b) => b.textContent?.trim())).toEqual(['Sign up with Google']);
    expect(root.querySelector('.or')?.textContent).toBe('or with email');
    expect(root.querySelector('#rg-email')).not.toBeNull();
  });

  it.each([['an empty list', { ok: true, data: [] }], ['a failed load', { ok: false }]])('render_%s_ShowsNeitherButtonsNorDivider', async (_label, result) => {
    state.page = { open: true, name: null, generalTerms: null, communityTerms: null };
    state.providers = result;
    const root = await render();
    expect(root.querySelector('button.ghost')).toBeNull();
    expect(root.querySelector('.or')).toBeNull();
    expect(root.querySelector('#rg-email')).not.toBeNull();
  });

  it('render_RegistrationClosed_ShowsNoProviderButtons', async () => {
    state.page = { open: false };
    state.providers = { ok: true, data: [{ id: 'google', displayName: 'Google' }] };
    const root = await render();
    expect(root.querySelector('button.ghost')).toBeNull();
    expect(root.querySelector('.or')).toBeNull();
  });
});
