// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file */
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, ref, type App } from 'vue';
import { createMemoryHistory, createRouter } from 'vue-router';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

vi.mock('../../src/api/account', () => ({ login: vi.fn(), resendConfirmation: vi.fn() }));
vi.mock('../../src/account/useRegistration', () => ({ useRegistration: () => ({ page: ref({ open: false }) }) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: { value: null }, refresh: vi.fn() }) }));
vi.mock('../../src/session/accountLanguage', () => ({ followAccountLanguage: vi.fn() }));
vi.mock('../../src/components/ExternalSignIn.vue', () => ({ default: defineComponent({ render: () => h('div') }) }));

const { default: SignInForm } = await import('../../src/components/SignInForm.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

describe('SignInForm', () => {
  // GOOG2: a new person refused at the external callback comes back here with the registration-closed code.
  it('errorQuery_RegistrationClosed_ShowsTheSameNoticeAsTheNormalRegistration', async () => {
    const root = document.createElement('div');
    document.body.append(root);
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/login', component: SignInForm }] });
    const app = createApp(defineComponent({ render: () => h(SignInForm) }));
    app.component('RouterLink', defineComponent({ setup: (_, { slots }) => () => h('a', slots.default?.()) }));
    app.use(createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } })).use(router);
    await router.push('/login?error=Community.RegistrationClosed');
    await router.isReady();
    app.mount(root);
    mounted.push({ app, root });
    await nextTick();
    await nextTick();

    expect(root.textContent).toContain(en['error.Community.RegistrationClosed']);
  });
});
