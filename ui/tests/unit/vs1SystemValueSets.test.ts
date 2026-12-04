// @vitest-environment jsdom
/// <reference types="vite/client" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';

const getValueSetFolder = vi.fn();
const listValueSets = vi.fn();
vi.mock('../../src/api/system', () => ({ getValueSetFolder }));
vi.mock('../../src/api/valueSets', () => ({ listValueSets }));

const { default: SystemValueSetsTab } = await import('../../src/admin/SystemValueSetsTab.vue');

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
  const app = createApp(SystemValueSetsTab);
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  for (let i = 0; i < 4; i++) await nextTick();
  return root;
}

describe('SystemValueSetsTab', () => {
  it('loaded_ListsIdKindLanguagesAndCodeCount', async () => {
    listValueSets.mockResolvedValueOnce({ ok: true, data: [{ id: 'icdo-topo', kind: 'topography', title: 'Topography', languages: ['de', 'en'], codeCount: 1234 }] });
    getValueSetFolder.mockResolvedValueOnce({ ok: true, data: { setting: 'ValueSets:Folder', folderName: 'valuesets' } });

    const root = await render();

    const row = root.querySelector('[data-testid="value-set-icdo-topo"]')!.textContent!;
    expect(row).toContain('icdo-topo');
    expect(row).toContain('Topography');
    expect(row).toContain('de, en');
    expect(row).toContain('1,234');
    expect(root.querySelector('[data-testid="value-sets-empty"]')).toBeNull();
  });

  it('empty_NamesTheSettingAndTheFolderNameOnly_NeverAFullPath', async () => {
    listValueSets.mockResolvedValueOnce({ ok: true, data: [] });
    getValueSetFolder.mockResolvedValueOnce({ ok: true, data: { setting: 'ValueSets:Folder', folderName: 'valuesets' } });

    const root = await render();

    const text = root.querySelector('[data-testid="value-sets-empty"]')!.textContent!;
    expect(text).toContain('ValueSets:Folder');
    expect(text).toContain('"valuesets"');
    expect(text).toContain('restart');
    expect(text).not.toContain('/');
    expect(text).not.toContain('\\');
    expect(root.querySelector('[data-testid="value-sets-table"]')).toBeNull();
  });

  it('empty_SettingNotSet_SaysSo', async () => {
    listValueSets.mockResolvedValueOnce({ ok: true, data: [] });
    getValueSetFolder.mockResolvedValueOnce({ ok: true, data: { setting: 'ValueSets:Folder', folderName: null } });

    const root = await render();

    expect(root.querySelector('[data-testid="value-sets-empty"]')!.textContent).toContain('is not set');
  });
});
