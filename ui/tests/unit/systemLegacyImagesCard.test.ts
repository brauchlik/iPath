// @vitest-environment jsdom
/// <reference types="vite/client" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';

const getLegacyImagesOverview = vi.fn();
vi.mock('../../src/api/system', () => ({ getLegacyImagesOverview }));

const { default: SystemLegacyImagesCard } = await import('../../src/admin/SystemLegacyImagesCard.vue');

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
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, flatJson: true, messages: { en: structuredClone(en) } });
  const app = createApp(SystemLegacyImagesCard);
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await Promise.resolve();
  await nextTick();
  return root;
}

const text = (root: HTMLElement, testid: string) => root.querySelector(`[data-testid="${testid}"]`)?.textContent?.trim();

describe('SystemLegacyImagesCard', () => {
  it('overview_FeatureOnOrOff_ShowsTheStateAndTheCountsPerStatus', async () => {
    const counts = [
      { status: 'NotChecked', count: 3 },
      { status: 'OnShare', count: 40 },
      { status: 'Moved', count: 0 },
      { status: 'Missing', count: 2 },
      { status: 'NeedsConversion', count: 1 },
    ];
    getLegacyImagesOverview.mockResolvedValueOnce({ ok: true, data: { enabled: true, reachable: true, counts, total: 46, files: 7 } });
    const on = await render();
    expect(text(on, 'legacy-images-state')).toBe(en['admin.system.legacyImages.on']);
    expect(text(on, 'legacy-images-OnShare')).toBe('40');
    expect(text(on, 'legacy-images-Missing')).toBe('2');
    expect(text(on, 'legacy-images-total')).toBe('46');
    expect(text(on, 'legacy-images-files')).toBe('7');

    getLegacyImagesOverview.mockResolvedValueOnce({ ok: true, data: { enabled: false, reachable: false, counts, total: 46, files: 7 } });
    const off = await render();
    expect(text(off, 'legacy-images-state')).toBe(en['admin.system.legacyImages.off']);
  });
});
