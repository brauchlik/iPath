import { getUserProfile, putUserProfile } from '../api/admin';
import { i18n, setLocale } from '../i18n';
import { isLocale, supportedLocales, type Locale } from '../i18n/locale';
import { offeredLocales, useSystemStatus } from './useSystemStatus';
import { useSession } from './useSession';

// UIMOB2: the account language (the profile's language), one setting for the UI and the mails. Signed in, the UI follows it.

// The language to switch to, or null to leave the UI as it is: the account has one, it is a language the app ships and the system admin
// still offers (activeLanguages; null: all), and it is not the one in use. A stored language that is no longer offered is neither applied nor overwritten.
export function accountLanguageToApply(
  accountLanguage: string | null | undefined,
  activeLanguages: readonly string[] | null,
  current: string,
): Locale | null {
  if (!isLocale(accountLanguage) || accountLanguage === current) return null;
  return offeredLocales(supportedLocales, activeLanguages, '').includes(accountLanguage) ? accountLanguage : null;
}

// After sign-in and at app start with a session: the browser's own choice stays stored (not remembered), so the signed-out pages keep it.
export async function followAccountLanguage(): Promise<void> {
  const wanted = accountLanguageToApply(useSession().me.value?.profile.language, useSystemStatus().value.activeLanguages, i18n.global.locale.value);
  if (wanted) await setLocale(wanted, { remember: false });
}

// The signed-in person chose a language in a switcher: it is saved to the account. The profile PUT replaces every field, so the profile is read
// first and sent back with the language (and its version token). false: not saved (the browser keeps the choice).
export async function saveAccountLanguage(language: string): Promise<boolean> {
  const id = useSession().me.value?.account.id;
  if (!id) return true; // signed out: nothing to save
  const read = await getUserProfile(id);
  if (!read.ok) return false;
  if (read.data.language === language) return true;
  const saved = await putUserProfile(id, { ...read.data, language });
  if (saved.ok) await useSession().refresh();
  return saved.ok;
}
