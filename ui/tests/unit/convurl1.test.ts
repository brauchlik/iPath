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
import UploadLinkPanel from '../../src/components/UploadLinkPanel.vue';

// CONVURL1: the Slide Converter is offered (case page block, About link) only when the installation configured its download page (App:ConverterUrl).
vi.mock('../../src/api/uploadLinks', () => ({ listUploadLinks: async () => ({ ok: true, data: [] }), createUploadLink: vi.fn(), revokeUploadLink: vi.fn() }));
vi.mock('../../src/account/useRegistration', () => ({ useRegistration: () => ({ page: ref(null) }) }));
vi.mock('../../src/components/BuildLine.vue', () => ({ default: { render: () => h('span') } }));
vi.mock('../../src/components/OpenSourceSection.vue', () => ({ default: { render: () => h('span') } }));

const { default: InfoBody } = await import('../../src/components/InfoBody.vue');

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
const panel = { caseId: 'case-1', enabled: true };

describe('Case page: the Slide Converter block', () => {
  it('converterUrlNull_ShowsNothingAboutTheSlideConverter', async () => {
    setStatus({ converterUrl: null });
    expect((await render(UploadLinkPanel, panel)).querySelector('[data-testid="upload-links"]')).toBeNull();
    setStatus({});
    expect((await render(UploadLinkPanel, panel)).textContent).toBe('');
  });

  it('converterUrlSet_ShowsTheBlock_WithTheDownloadLinkToThatAddress', async () => {
    setStatus({ converterUrl: 'https://docs.example.org/slide-converter.html' });
    const root = await render(UploadLinkPanel, panel);
    expect(root.querySelector('[data-testid="upload-links"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="upload-link-download"]')?.getAttribute('href')).toBe('https://docs.example.org/slide-converter.html');
  });
});

describe('About: link to the Slide Converter', () => {
  it('converterUrlSet_ShowsTheLinkInANewTab', async () => {
    setStatus({ converterUrl: 'https://docs.example.org/slide-converter.html' });
    const link = (await render(InfoBody, about)).querySelector('[data-testid="about-converter"] a');
    expect(link?.getAttribute('href')).toBe('https://docs.example.org/slide-converter.html');
    expect(link?.getAttribute('target')).toBe('_blank');
    expect(link?.textContent).toBe('Download the Slide Converter');
  });

  it('converterUrlNull_ShowsNoLink', async () => {
    setStatus({ converterUrl: null });
    expect((await render(InfoBody, about)).querySelector('[data-testid="about-converter"]')).toBeNull();
  });
});
