import { createI18n } from 'vue-i18n';
import en from '../locales/en.json';
import { initialLocale, storeLocale, unflatten, type Locale } from './locale';

const browserStorage = () => window.localStorage;

export const i18n = createI18n({
  legacy: false,
  locale: 'en' as Locale,
  fallbackLocale: 'en',
  // de and fr are loaded on first use (setLocale); only the chosen language is downloaded.
  messages: { en: unflatten(en), de: {}, fr: {} },
  missingWarn: false,
  fallbackWarn: false,
});

export const loaders: Record<Exclude<Locale, 'en'>, () => Promise<{ default: Record<string, string> }>> = {
  de: () => import('../locales/de.json'),
  fr: () => import('../locales/fr.json'),
};

const loaded = new Set<Locale>(['en']);

async function loadMessages(locale: Locale): Promise<boolean> {
  if (loaded.has(locale) || locale === 'en') {
    return true;
  }

  try {
    const messages = (await loaders[locale]()).default;
    i18n.global.setLocaleMessage(locale, unflatten(messages));
    loaded.add(locale);
    return true;
  } catch {
    return false;
  }
}

// A language file that cannot be loaded (offline, a new deployment replaced it) falls back to English, never to a blank page.
export async function setLocale(wanted: Locale, options: { remember: boolean } = { remember: true }): Promise<void> {
  const locale = (await loadMessages(wanted)) ? wanted : 'en';
  i18n.global.locale.value = locale;
  document.documentElement.lang = locale;
  if (options.remember && locale === wanted) {
    storeLocale(browserStorage, locale);
  }
}

export async function startLocale(): Promise<void> {
  await setLocale(initialLocale(browserStorage, navigator.languages ?? [navigator.language]), { remember: false });
}
