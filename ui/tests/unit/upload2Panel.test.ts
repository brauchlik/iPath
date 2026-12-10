// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';
import UploadLinkPanel from '../../src/components/UploadLinkPanel.vue';
import { useSystemStatus } from '../../src/session/useSystemStatus';

// CONVURL1: the Slide Converter block shows only when the installation configured its download page.
useSystemStatus().value = { ...useSystemStatus().value, converterUrl: 'https://docs.example.org/slide-converter.html' };

HTMLDialogElement.prototype.showModal = function showModal() { this.setAttribute('open', ''); };

const createUploadLink = vi.fn();
vi.mock('../../src/api/uploadLinks', () => ({
  listUploadLinks: async () => ({ ok: true, data: [] }),
  createUploadLink: (...args: unknown[]) => createUploadLink(...args) as unknown,
  revokeUploadLink: vi.fn(),
}));

const mounted: { app: App; root: HTMLElement }[] = [];

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }

  document.body.innerHTML = '';
  createUploadLink.mockReset();
});

async function mount(): Promise<HTMLElement> {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(UploadLinkPanel, { caseId: 'case-1' }) });
  app.use(createI18n({ legacy: false, locale: 'en', messages: { en } })).mount(root);
  mounted.push({ app, root });
  await nextTick();
  return root;
}

// UPLOAD2: the creator is told plainly what the holder of the link sees; a repeated press makes one link only.
describe('UploadLinkPanel: the link dialog', () => {
  it('shownDialog_SaysWhoCanSeeTheTitleAndGroupName', async () => {
    createUploadLink.mockResolvedValue({ ok: true, data: { id: 'l', ticket: 't', url: 'https://example.test/upload#t', expiresOn: '2026-12-11T09:00:00Z' } });
    const root = await mount();

    (root.querySelector('[data-testid="upload-link-make"]') as HTMLButtonElement).click();
    await nextTick();
    await nextTick();

    expect(document.body.querySelector('[data-testid="upload-link-visibility"]')!.textContent).toContain("Anyone who holds this link can see this case's title and group name and can add Slide Scans to this case.");
    for (const messages of [de, fr] as Record<string, string>[]) expect(messages['uplink.visibility']).toBeTruthy();
  });

  it('doublePress_MakesOneLink', async () => {
    let finish: (value: unknown) => void = () => undefined;
    createUploadLink.mockReturnValue(new Promise((resolve) => { finish = resolve; }));
    const root = await mount();
    const button = root.querySelector('[data-testid="upload-link-make"]') as HTMLButtonElement;

    button.click();
    button.click();
    finish({ ok: true, data: { id: 'l', ticket: 't', url: 'u', expiresOn: '2026-12-11T09:00:00Z' } });
    await nextTick();

    expect(createUploadLink).toHaveBeenCalledTimes(1);
  });
});
