// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import UploadLinkPanel from '../../src/components/UploadLinkPanel.vue';
import { useSystemStatus } from '../../src/session/useSystemStatus';
import { createUploadLink, listUploadLinks } from '../../src/api/uploadLinks';

// CONVURL1: the Slide Converter block shows only when the installation configured its download page.
useSystemStatus().value = { ...useSystemStatus().value, converterUrl: 'https://docs.example.org/slide-converter.html' };

vi.mock('../../src/api/uploadLinks', () => ({
  listUploadLinks: vi.fn(async () => ({ ok: true, data: [] })),
  createUploadLink: vi.fn(),
  revokeUploadLink: vi.fn(),
}));

// jsdom has no modal dialog support: the dialog's open/close calls are stubs.
HTMLDialogElement.prototype.showModal ??= function showModal(this: HTMLDialogElement) { this.setAttribute('open', ''); };
HTMLDialogElement.prototype.close ??= function close(this: HTMLDialogElement) { this.removeAttribute('open'); };

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  document.body.innerHTML = '';
});

function mount(caseId = 'case-1'): HTMLElement {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(UploadLinkPanel, { caseId, enabled: true }) });
  app.use(createI18n({ legacy: false, locale: 'en', messages: { en }, missingWarn: false, fallbackWarn: false })).mount(root);
  mounted.push({ app, root });
  return root;
}

const flush = async () => { for (let i = 0; i < 5; i++) { await Promise.resolve(); await nextTick(); } };
const made = { ok: true, data: { id: 'l1', url: 'https://example.org/upload#ticket', expiresOn: new Date(Date.now() + 86_400_000).toISOString() } };

// UPLINK2: next to the main button, an icon button makes a link and copies it straight to the clipboard; a download link points to the configured Slide Converter page.
describe('UploadLinkPanel copy and download', () => {
  it('copyNow_PutsTheLinkOnTheClipboard_WithoutTheDialog', async () => {
    const write = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText: write }, configurable: true });
    vi.mocked(createUploadLink).mockResolvedValue(made as never);
    const root = mount();
    (root.querySelector('[data-testid="upload-link-copy-now"]') as HTMLButtonElement).click();
    await flush();

    expect(write).toHaveBeenCalledWith('https://example.org/upload#ticket');
    expect(root.querySelector('[data-testid="upload-link-copied"]')).not.toBeNull();
    expect(document.body.querySelector('[data-testid="upload-link-dialog"]')).toBeNull();
  });

  it('copyNow_ClipboardRefused_ShowsTheDialogSoTheLinkIsNotLost', async () => {
    Object.defineProperty(navigator, 'clipboard', { value: { writeText: vi.fn().mockRejectedValue(new Error('denied')) }, configurable: true });
    vi.mocked(createUploadLink).mockResolvedValue(made as never);
    const root = mount();
    (root.querySelector('[data-testid="upload-link-copy-now"]') as HTMLButtonElement).click();
    await flush();

    expect(root.querySelector('[data-testid="upload-link-copied"]')).toBeNull();
    expect(document.body.querySelector('[data-testid="upload-link-dialog"]')).not.toBeNull();
    expect(document.body.querySelector('[data-testid="upload-link-dialog-download"] a')?.getAttribute('href')).toBe('https://docs.example.org/slide-converter.html');
  });

  it('copyNow_AgainOnTheSameCase_ReusesTheLinkThatStillWorks_AndMakesNoNewOne', async () => {
    const write = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText: write }, configurable: true });
    vi.mocked(createUploadLink).mockReset().mockResolvedValue(made as never);
    const root = mount('case-reuse');
    const copy = () => (root.querySelector('[data-testid="upload-link-copy-now"]') as HTMLButtonElement).click();
    copy();
    await flush();
    copy();
    await flush();

    expect(createUploadLink).toHaveBeenCalledTimes(1);
    expect(write).toHaveBeenCalledTimes(2);
  });

  it('copyNow_HeldLinkExpired_MakesANewOne', async () => {
    const write = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText: write }, configurable: true });
    const old = { ok: true, data: { ...made.data, expiresOn: new Date(Date.now() - 1000).toISOString() } };
    vi.mocked(createUploadLink).mockReset().mockResolvedValueOnce(old as never).mockResolvedValueOnce(made as never);
    const root = mount('case-expired');
    const copy = () => (root.querySelector('[data-testid="upload-link-copy-now"]') as HTMLButtonElement).click();
    copy();
    await flush();
    copy();
    await flush();

    expect(createUploadLink).toHaveBeenCalledTimes(2);
  });

  // SCHEME1b: the page learns that the converter opened the link from the server ("last used"); when that does not happen, the dialog with the explanation shows.
  async function openOnWindows(caseId: string, lastUsedOn: string | null, wait: number) {
    vi.useFakeTimers();
    useSystemStatus().value = { ...useSystemStatus().value, converterOpen: true };
    const agent = vi.spyOn(navigator, 'userAgent', 'get').mockReturnValue('Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/126');
    const opened: string[] = [];
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { opened.push(this.getAttribute('href') ?? ''); });
    vi.mocked(createUploadLink).mockReset().mockResolvedValue(made as never);
    vi.mocked(listUploadLinks).mockReset().mockResolvedValue({ ok: true, data: [{ id: 'l1', lastUsedOn }] } as never);
    const root = mount(caseId);
    (root.querySelector('[data-testid="upload-link-make"]') as HTMLButtonElement).click();
    await vi.advanceTimersByTimeAsync(0);
    const during = root.querySelector('[data-testid="upload-link-launched"]') !== null;
    await vi.advanceTimersByTimeAsync(wait);
    const result = { root, opened, during };
    click.mockRestore();
    agent.mockRestore();
    vi.useRealTimers();
    useSystemStatus().value = { ...useSystemStatus().value, converterOpen: false };
    return result;
  }

  it('mainButton_OnWindows_OpensTheConverterAddress_AndWhenTheServerSeesTheLinkUsed_NoDialog', async () => {
    const { root, opened, during } = await openOnWindows('case-open', new Date().toISOString(), 2000);

    expect(opened).toEqual([`ipath-wsi://open?link=${encodeURIComponent('https://example.org/upload#ticket')}`]);
    expect(during).toBe(true);
    expect(root.querySelector('[data-testid="upload-link-launched"]')).toBeNull();
    expect(document.body.querySelector('[data-testid="upload-link-dialog"]')).toBeNull();
  });

  it('mainButton_OnWindows_LinkNeverUsed_ShowsTheDialogWithTheExplanationAndTheDownloadLink', async () => {
    const { root } = await openOnWindows('case-notopened', null, 14000);

    expect(root.querySelector('[data-testid="upload-link-launched"]')).toBeNull();
    expect(document.body.querySelector('[data-testid="upload-link-dialog"]')).not.toBeNull();
    expect(document.body.querySelector('[data-testid="upload-link-notopened"] a')?.getAttribute('href')).toBe('https://docs.example.org/slide-converter.html');
    expect(document.body.querySelector('[data-testid="upload-link-url"]')).not.toBeNull();
  });

  it('mainButton_OpenSwitchedOff_ShowsTheDialogEvenOnWindows', async () => {
    useSystemStatus().value = { ...useSystemStatus().value, converterOpen: false };
    const agent = vi.spyOn(navigator, 'userAgent', 'get').mockReturnValue('Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/126');
    vi.mocked(createUploadLink).mockReset().mockResolvedValue(made as never);
    const root = mount('case-off');
    (root.querySelector('[data-testid="upload-link-make"]') as HTMLButtonElement).click();
    await flush();

    expect(document.body.querySelector('[data-testid="upload-link-dialog"]')).not.toBeNull();
    agent.mockRestore();
  });

  it('downloadLink_PointsToTheConfiguredPage', () => {
    const link = mount().querySelector('[data-testid="upload-link-download"]') as HTMLAnchorElement;

    expect(link.getAttribute('href')).toBe('https://docs.example.org/slide-converter.html');
    expect(link.getAttribute('target')).toBe('_blank');
  });
});
