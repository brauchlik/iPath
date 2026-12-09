import { isLocale } from '../i18n/locale';

// UIMOB2: the account language on the profile form (the person's own profile).

// What a Save sends as the language. The select shows the language of the page while the account has none; a Save stores what it shows (as the
// NOTIF2 select did). Another person's profile never sends one (null: left out, the stored value stays).
export function languageToSave(own: boolean, formLanguage: string | null, uiLocale: string): string | null {
  if (!own) return null;
  return formLanguage ?? (isLocale(uiLocale) ? uiLocale : null);
}

interface Held { version: string; language: string | null }

// Something else saved the profile while the form is open (the language chosen in the menu or the header): the form takes the new version token,
// and the new language unless the person has changed that select themself; the other typed edits stay.
export function adoptSavedProfile<T extends Held>(original: T, form: T, saved: Held): { original: T; form: T } {
  const untouched = form.language === original.language;
  return {
    original: { ...original, version: saved.version, language: saved.language },
    form: { ...form, version: saved.version, language: untouched ? saved.language : form.language },
  };
}
