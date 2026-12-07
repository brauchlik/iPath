// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

const providers = vi.hoisted(() => ({ result: { ok: true, data: [] } as { ok: boolean; data?: unknown[] } }));
vi.mock('../../src/api/account', async (original) => ({
  ...(await original<typeof import('../../src/api/account')>()),
  getExternalProviders: async () => providers.result,
}));
vi.mock('vue-router', () => ({ useRoute: () => ({ query: {} }), useRouter: () => ({ push: async () => {} }) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: ref(null), refresh: async () => {} }) }));
vi.mock('../../src/account/useRegistration', () => ({ useRegistration: () => ({ page: ref(null) }) }));
vi.mock('../../src/content/useFrontPage', () => ({ useFrontPage: () => ({ front: ref(null), checked: ref(true) }) }));
const passThrough = { render(this: { $slots: { default?: () => unknown[] } }) { return h('div', this.$slots.default?.() as never); } };
vi.mock('../../src/components/PublicLayout.vue', () => ({ default: passThrough }));
vi.mock('../../src/components/NewsList.vue', () => ({ default: { render: () => h('div') } }));

const { default: LandingView } = await import('../../src/components/LandingView.vue');
const { default: LoginPage } = await import('../../src/pages/LoginPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

async function render(page: unknown) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(page as never);
  app.use(createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } })).component('RouterLink', { render(this: { $slots: { default?: () => unknown[] } }) { return h('a', this.$slots.default?.() as never); } }).mount(root);
  mounted.push({ app, root });
  await new Promise((resolve) => setTimeout(resolve, 0));
  await nextTick();
  return root;
}

const google = { id: 'google', displayName: 'Google' };

describe.each([['the front page', LandingView], ['/login', LoginPage]])('%s', (_name, page) => {
  it('render_OneProvider_ShowsTheButtonAndTheDivider', async () => {
    providers.result = { ok: true, data: [google] };
    const root = await render(page);
    const buttons = [...root.querySelectorAll('button.ghost')];
    expect(buttons.map((b) => b.textContent?.trim())).toEqual(['Sign in with Google']);
    expect(root.querySelector('.or')?.textContent).toBe('or with email');
    expect(root.querySelector('#si-email')).not.toBeNull();
  });

  it.each([['an empty list', { ok: true, data: [] }], ['a failed load', { ok: false }]])('render_%s_ShowsNeitherButtonsNorDivider', async (_label, result) => {
    providers.result = result;
    const root = await render(page);
    expect(root.querySelector('button.ghost')).toBeNull();
    expect(root.querySelector('.or')).toBeNull();
    expect(root.querySelector('#si-email')).not.toBeNull();
  });
});
