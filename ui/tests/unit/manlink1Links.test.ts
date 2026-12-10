// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter } from 'vue-router';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import type { SystemStatus } from '../../src/api/system';
import { useSystemStatus } from '../../src/session/useSystemStatus';

// MANLINK1: the About page links to the user manual when the installation has set its address; the public header (signed out) links to About;
// the logo is the original wordmark as an image with the product name as its text.
vi.mock('../../src/account/useRegistration', () => ({ useRegistration: () => ({ page: ref(null) }) }));
vi.mock('../../src/components/BuildLine.vue', () => ({ default: { render: () => h('span') } }));
vi.mock('../../src/components/OpenSourceSection.vue', () => ({ default: { render: () => h('span') } }));

const { default: InfoBody } = await import('../../src/components/InfoBody.vue');
const { default: PublicHeader } = await import('../../src/components/PublicHeader.vue');
const { default: BrandWordmark } = await import('../../src/components/BrandWordmark.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

async function render(component: object, props: Record<string, unknown> = {}) {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/:p(.*)*', component: { render: () => h('div') } }] });
  await router.push('/');
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(component, props) });
  app.use(router).use(createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } })).mount(root);
  mounted.push({ app, root });
  await nextTick();
  return root;
}

const setStatus = (extra: Partial<SystemStatus>) => {
  useSystemStatus().value = { readOnly: false, readOnlyMessage: null, activeLanguages: null, contactAddress: null, uiBuild: null, version: null, commit: null, builtOn: null, ...extra };
};
const about = { kind: 'about', status: 'missing', page: null, contact: null };

describe('About: link to the user manual', () => {
  it('manualUrl_Set_ShowsALinkThatOpensInANewTab', async () => {
    setStatus({ manualUrl: 'https://docs.example.org/' });
    const link = (await render(InfoBody, about)).querySelector('[data-testid="about-manual"] a');
    expect(link?.getAttribute('href')).toBe('https://docs.example.org/');
    expect(link?.getAttribute('target')).toBe('_blank');
    expect(link?.getAttribute('rel')).toContain('noopener');
    expect(link?.textContent).toBe('Read the user manual');
  });

  it('manualUrl_NullOrMissing_ShowsNoLink', async () => {
    setStatus({ manualUrl: null });
    expect((await render(InfoBody, about)).querySelector('[data-testid="about-manual"]')).toBeNull();
    setStatus({});
    expect((await render(InfoBody, about)).querySelector('[data-testid="about-manual"]')).toBeNull();
  });

  it('help_ManualUrlSet_ShowsNoLinkThere', async () => {
    setStatus({ manualUrl: 'https://docs.example.org/' });
    expect((await render(InfoBody, { ...about, kind: 'help' })).querySelector('[data-testid="about-manual"]')).toBeNull();
  });
});

describe('Public header', () => {
  it('signedOut_ShowsAnAboutLinkToTheAboutPage', async () => {
    const link = (await render(PublicHeader)).querySelector('[data-testid="pub-about"]');
    expect(link?.textContent).toBe('About');
    expect(link?.getAttribute('href')).toBe('/about');
  });
});

describe('Logo', () => {
  it('wordmark_IsAnImageNamedIPath', async () => {
    const img = (await render(BrandWordmark)).querySelector('img.wordmark');
    expect(img?.getAttribute('alt')).toBe('iPath');
    expect(img?.getAttribute('src')).toBeTruthy();
  });
});
