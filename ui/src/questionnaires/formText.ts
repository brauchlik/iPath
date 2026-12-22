import type { FhirQuestionnaire, QuestionnaireResponse } from './fhir';
import { answerCount, answerGroups, formWords, questionnaireLanguage, readableText, templateFor, type AnswerGroup, type TemplateText, type TextMode, type TextWords } from './responseToText';
import type { TemplateBlock } from './templateMarkdown';
import { parseResponse } from './sanitizeResponse';

// What the case page and the wizard's "How the case will read" show for a form (mockup 09 and 17): the readable text (the summary, or the
// form's template of the FORM's language (TPLLANG1, see templateFor), or the answer list, by the questionnaire's text mode) and the grouped list that "Show form" /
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
  // TPLMD1: the template's Markdown as blocks for the page, or null (no mark in it, or not Template mode): the page then shows `text`.
  blocks: TemplateBlock[] | null;
  // The mode that really made the text (a Template without template or an empty Summary gives AnswerList).
  mode: TextMode;
  usesTemplate: boolean;
  groups: AnswerGroup[];
  count: number;
}

function parseJson(json: string): unknown {
  try {
    return JSON.parse(json) as unknown;
  } catch {
    return null;
  }
}

function parseForm(form: unknown): Pick<FhirQuestionnaire, 'item'> | null {
  return typeof form === 'object' && form !== null && Array.isArray((form as { item?: unknown }).item) ? (form as FhirQuestionnaire) : null;
}

export function formText(source: FormSource, language: string, words: TextWords): FormText {
  const parsed = parseJson(source.questionnaire);
  const form = parseForm(parsed);
  const response = typeof source.response === 'string' ? parseResponse(source.response) : source.response;
  const formLanguage = questionnaireLanguage(parsed);
  const effective = formWords(formLanguage, words);
  const template = templateFor(source.templates, language, formLanguage);
  const groups = answerGroups(form, response, effective);
  const { mode, text, blocks } = readableText(form, response, source.textMode, template, effective);
  return {
    text,
    blocks,
    mode,
    usesTemplate: mode === 'Template',
    groups,
    count: answerCount(groups),
  };
}
