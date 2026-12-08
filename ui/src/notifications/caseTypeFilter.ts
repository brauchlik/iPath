import { caseTypeKey, caseTypes } from '../content/caseTypes';

// NOTIF2: the case-type ("method") filter of the notification settings: ticked case types, none ticked = every case type. The choices are the four types of
// the case wizard, the group's own list when there is one, and any ticked value that is neither (so a save never drops it). Pure, so the profile block and the
// group dialog build the same list. Values compare without regard to case, as the server does.
export interface CaseTypeChoice {
  code: string;
  // The locale key of a built-in type's name; null: the code is shown as it is (a group's own text).
  key: string | null;
}

const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

export const isTicked = (selected: readonly string[], code: string): boolean => selected.some((s) => same(s, code));

export function toggleCaseType(selected: readonly string[], code: string): string[] {
  return isTicked(selected, code) ? selected.filter((s) => !same(s, code)) : [...selected, code];
}

export function caseTypeChoices(selected: readonly string[], groupTypes: readonly string[] = []): CaseTypeChoice[] {
  const codes: string[] = [...caseTypes];
  for (const code of [...groupTypes, ...selected]) {
    if (!codes.some((c) => same(c, code))) {
      codes.push(code);
    }
  }

  return codes.map((code) => ({ code, key: caseTypeKey(code) }));
}

// NOTIF2: what the mail-language select shows: the saved language, else the language of the page (the server mails in English while none is saved).
export const mailLanguageShown = (saved: string | null, pageLocale: string): string => saved ?? pageLocale;
