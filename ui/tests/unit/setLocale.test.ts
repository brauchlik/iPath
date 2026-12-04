import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { i18n, loaders, setLocale } from '../../src/i18n';

const realDe = loaders.de;
const setItem = vi.fn();

beforeEach(() => {
  vi.stubGlobal('document', { documentElement: { lang: 'en' } });
  vi.stubGlobal('window', { localStorage: { setItem } });
});

afterEach(() => {
  loaders.de = realDe;
  i18n.global.locale.value = 'en';
  setItem.mockReset();
  vi.unstubAllGlobals();
});

describe('setLocale', () => {
  it('setLocale_LanguageFileFailsToLoad_FallsBackToEnglishWithoutThrowing', async () => {
    loaders.de = () => Promise.reject(new TypeError('Failed to fetch dynamically imported module'));

    await expect(setLocale('de')).resolves.toBeUndefined();

    expect(i18n.global.locale.value).toBe('en');
    expect(document.documentElement.lang).toBe('en');
    expect(setItem).not.toHaveBeenCalled();
  });

  it('setLocale_LanguageFileLoads_SwitchesAndRemembers', async () => {
    await setLocale('de');

    expect(i18n.global.locale.value).toBe('de');
    expect(document.documentElement.lang).toBe('de');
    expect(setItem).toHaveBeenCalledWith('ipath.locale', 'de');
  });
});
