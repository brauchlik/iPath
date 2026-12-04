import type { FhirQuestionnaire, QuestionnaireResponse } from './fhir';
import { answerCount, answerGroups, readableText, templateFor, type AnswerGroup, type TemplateText, type TextMode, type TextWords } from './responseToText';
import { parseResponse } from './sanitizeResponse';

// What the case page and the wizard's "How the case will read" show for a form (mockup 09 and 17): the readable text (the summary, or the
// form's template of the reader's language, or the answer list, by the questionnaire's text mode) and the grouped list that "Show form" /
// "Show all answers" folds out. The same text for every viewer, the group and the sender. Everything is plain text; the stored
// response is untrusted and goes through parseResponse (sanitizeResponse) first.
export interface FormSource {
  questionnaire: string;
  response: string | QuestionnaireResponse;
  textMode: TextMode;
  templates: readonly TemplateText[];
}

export interface FormText {
  text: string;
  // The mode that really made the text (a Template without template or an empty Summary gives AnswerList).
  mode: TextMode;
  usesTemplate: boolean;
  groups: AnswerGroup[];
  count: number;
}

function parseForm(json: string): Pick<FhirQuestionnaire, 'item'> | null {
  try {
    const form = JSON.parse(json) as unknown;
    return typeof form === 'object' && form !== null && Array.isArray((form as { item?: unknown }).item) ? (form as FhirQuestionnaire) : null;
  } catch {
    return null;
  }
}

export function formText(source: FormSource, language: string, words: TextWords): FormText {
  const form = parseForm(source.questionnaire);
  const response = typeof source.response === 'string' ? parseResponse(source.response) : source.response;
  const template = templateFor(source.templates, language);
  const groups = answerGroups(form, response, words);
  const { mode, text } = readableText(form, response, source.textMode, template, words);
  return {
    text,
    mode,
    usesTemplate: mode === 'Template',
    groups,
    count: answerCount(groups),
  };
}
