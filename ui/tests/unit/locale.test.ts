import { describe, expect, it, vi } from 'vitest';
import { browserLocale, initialLocale, readStoredLocale, storageKey, storeLocale, unflatten } from '../../src/i18n/locale';

function memoryStorage(values: Record<string, string> = {}): Storage {
  return {
    getItem: (k) => values[k] ?? null,
    setItem: (k, v) => {
      values[k] = v;
    },
    removeItem: (k) => {
      delete values[k];
    },
    clear: () => undefined,
    key: () => null,
    length: 0,
  };
}

const throwingStorage = () => {
  throw new DOMException('The operation is insecure.', 'SecurityError');
};

describe('locale', () => {
  it.each([
    [['de-CH', 'en'], 'de'],
    [['fr-FR'], 'fr'],
    [['it-IT', 'fr-CH'], 'fr'],
    [['EN-us'], 'en'],
    [['it', 'es'], null],
    [[], null],
  ])('browserLocale_%j_Returns%j', (languages, expected) => {
    expect(browserLocale(languages)).toBe(expected);
  });

  it('initialLocale_StoredChoice_WinsOverBrowser', () => {
    expect(initialLocale(() => memoryStorage({ [storageKey]: 'fr' }), ['de-DE'])).toBe('fr');
  });

  it('initialLocale_NothingStoredUnknownBrowserLanguage_English', () => {
    expect(initialLocale(() => memoryStorage(), ['it-IT'])).toBe('en');
  });

  it('initialLocale_StoredValueNotALocale_FallsBackToBrowser', () => {
    expect(initialLocale(() => memoryStorage({ [storageKey]: 'xx' }), ['de'])).toBe('de');
  });

  it('readStoredLocale_StorageThrows_ReturnsNull', () => {
    expect(readStoredLocale(throwingStorage)).toBeNull();
    const getItem = vi.fn(() => {
      throw new Error('blocked');
    });
    expect(readStoredLocale(() => ({ ...memoryStorage(), getItem }))).toBeNull();
  });

  it('storeLocale_StorageThrows_DoesNotThrow', () => {
    const setItem = vi.fn(() => {
      throw new DOMException('Quota', 'QuotaExceededError');
    });
    expect(() => storeLocale(() => ({ ...memoryStorage(), setItem }), 'de')).not.toThrow();
    expect(() => storeLocale(throwingStorage, 'de')).not.toThrow();
  });

  it('storeLocale_Works_KeepsOnlyTheLanguageCode', () => {
    const values: Record<string, string> = {};
    storeLocale(() => memoryStorage(values), 'fr');
    expect(values).toEqual({ [storageKey]: 'fr' });
  });

  it('unflatten_FlatKeys_NestedForVueI18n', () => {
    expect(unflatten({ 'account.login.email': 'Email', 'account.login.password': 'Password', 'common.back': 'Back' })).toEqual({
      account: { login: { email: 'Email', password: 'Password' } },
      common: { back: 'Back' },
    });
  });
});
