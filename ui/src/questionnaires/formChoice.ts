import { caseTypeFromResponse } from './caseType';
import type { QuestionnaireResponse } from './fhir';

// The questionnaire page of the case wizard (W2, WIZ3). The server matches the forms of a site (nearest ICD-O level, admin order: rules M1 to
// M5) and the wizard keeps that order; pick is the sender's "Select form ▾" choice: null = the default (the first), or a questionnaire id.
export type FormPick = string | null;

export interface FormOption {
  questionnaireId: string;
}

export function chosenForm<T extends FormOption>(forms: readonly T[], pick: FormPick): T | null {
  return forms.find((form) => form.questionnaireId === pick) ?? forms[0] ?? null;
}

// The case type that goes with the save (WIZ3): the type chosen on the first page stays, unless the shown questionnaire's case-type answer
// defines one; then the questionnaire's wins. A form without that item, or with it unanswered, leaves the chosen type.
export const caseTypeForSave = (response: QuestionnaireResponse | null, chips: string | null): string | null => caseTypeFromResponse(response) ?? chips;

// A short plain-text description of a form for the "Select form" menu: the FHIR description, else nothing.
export function formDescription(questionnaire: string): string {
  try {
    const parsed = JSON.parse(questionnaire) as { description?: unknown };
    return typeof parsed.description === 'string' ? parsed.description.replace(/\s+/g, ' ').trim().slice(0, 120) : '';
  } catch {
    return '';
  }
}
