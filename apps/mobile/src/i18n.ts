import { createI18n } from 'vue-i18n';
import uiEn from '@ui/locales/en.json';
import { initialLocale, storeLocale, unflatten, type Locale } from '@ui/i18n/locale';
import en from './locales/en.json';

const storage = () => window.localStorage;

// The web UI's strings (the shared components use them) and the app's own (mobile.*) in one catalogue per language. de and fr are loaded on use.
export const i18n = createI18n({
  legacy: false,
  locale: 'en' as Locale,
  fallbackLocale: 'en',
  messages: { en: unflatten({ ...uiEn, ...en }), de: {}, fr: {} },
  missingWarn: false,
  fallbackWarn: false,
});

const loaders: Record<Exclude<Locale, 'en'>, () => Promise<Record<string, string>>> = {
  de: async () => ({ ...(await import('@ui/locales/de.json')).default, ...(await import('./locales/de.json')).default }),
  fr: async () => ({ ...(await import('@ui/locales/fr.json')).default, ...(await import('./locales/fr.json')).default }),
};
const loaded = new Set<Locale>(['en']);

export async function setLocale(wanted: Locale, remember = true): Promise<void> {
  let locale: Locale = 'en';
  if (wanted === 'en' || loaded.has(wanted)) {
    locale = wanted;
  } else {
    try {
      i18n.global.setLocaleMessage(wanted, unflatten(await loaders[wanted]()));
      loaded.add(wanted);
      locale = wanted;
    } catch {
      locale = 'en';
    }
  }

  i18n.global.locale.value = locale;
  document.documentElement.lang = locale;
  if (remember && locale === wanted) storeLocale(storage, locale);
}

export const startLocale = () => setLocale(initialLocale(storage, navigator.languages ?? [navigator.language]), false);
