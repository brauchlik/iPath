// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import UploadLinkPanel from '../../src/components/UploadLinkPanel.vue';
import { useSystemStatus } from '../../src/session/useSystemStatus';

// CONVURL1: the Slide Converter block shows only when the installation configured its download page.
useSystemStatus().value = { ...useSystemStatus().value, converterUrl: 'https://docs.example.org/slide-converter.html' };

vi.mock('../../src/api/uploadLinks', () => ({
  listUploadLinks: async () => ({ ok: true, data: [] }),
  createUploadLink: vi.fn(),
  revokeUploadLink: vi.fn(),
}));

const mounted: { app: App; root: HTMLElement }[] = [];

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

function mount(enabled: boolean): HTMLElement {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(UploadLinkPanel, { caseId: 'case-1', enabled }) });
  app.use(createI18n({ legacy: false, locale: 'en', messages: { en } })).mount(root);
  mounted.push({ app, root });
  return root;
}

// R47: while Slide Scan upload is off for the case's group, nothing about the Slide Converter is shown, not even inactive.
describe('UploadLinkPanel', () => {
  it('slideScanOff_ShowsNothingAtAll', () => {
    const root = mount(false);

    expect(root.querySelector('[data-testid="upload-links"]')).toBeNull();
    expect(root.textContent).toBe('');
  });

  it('slideScanOn_ShowsTheEnabledButton', () => {
    const root = mount(true);

    expect((root.querySelector('[data-testid="upload-link-make"]') as HTMLButtonElement).disabled).toBe(false);
  });
});
