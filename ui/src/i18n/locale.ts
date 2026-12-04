export const supportedLocales = ['en', 'de', 'fr'] as const;
export type Locale = (typeof supportedLocales)[number];

// The switcher's list until GET /api/languages exists (iteration 2). Each name in its own language.
export const localeNames: Readonly<Record<Locale, string>> = { en: 'English', de: 'Deutsch', fr: 'Français' };

export const storageKey = 'ipath.locale';

export function isLocale(value: unknown): value is Locale {
  return typeof value === 'string' && (supportedLocales as readonly string[]).includes(value);
}

// localStorage can be missing or throw (private mode, blocked storage, a sandboxed frame): the page works without it.
export function readStoredLocale(storage: () => Storage | undefined): Locale | null {
  try {
    const value = storage()?.getItem(storageKey);
    return isLocale(value) ? value : null;
  } catch {
    return null;
  }
}

export function storeLocale(storage: () => Storage | undefined, locale: Locale): void {
  try {
    storage()?.setItem(storageKey, locale);
  } catch {
    // Not kept; the choice lasts until the page is reloaded.
  }
}

export function browserLocale(languages: readonly string[]): Locale | null {
  for (const language of languages) {
    const primary = language.split('-')[0]?.toLowerCase();
    if (isLocale(primary)) {
      return primary;
    }
  }

  return null;
}

export function initialLocale(storage: () => Storage | undefined, languages: readonly string[]): Locale {
  return readStoredLocale(storage) ?? browserLocale(languages) ?? 'en';
}

type Messages = { [key: string]: string | Messages };

// The locale files are flat ("account.login.email": "Email"), as Weblate edits them; vue-i18n resolves keys as paths.
// The key check makes sure no key is the prefix of another, so nothing is overwritten here.
export function unflatten(flat: Record<string, string>): Messages {
  const root: Messages = {};
  for (const [key, value] of Object.entries(flat)) {
    const parts = key.split('.');
    let node = root;
    for (const part of parts.slice(0, -1)) {
      const next = node[part];
      if (typeof next === 'object') {
        node = next;
      } else {
        const created: Messages = {};
        node[part] = created;
        node = created;
      }
    }

    node[parts[parts.length - 1] as string] = value;
  }

  return root;
}
