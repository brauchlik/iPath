import type { FhirCoding, FhirQuestionnaire, QuestionnaireItem, QuestionnaireResponse, ResponseAnswer, ResponseItem } from './fhir';

// QCODE1: an old response holds display-only answers (`valueCoding {display: "Yes"}`, no code, no system). LHC-Forms shows an answer only when its coding has
// the same system AND code as one of the form's options, so merged into a form whose options are coded such an answer shows nothing, its enableWhen gates
// stay closed and Save writes nothing. This puts the form's own coding on every such answer. Pure logic, no browser.

// The inline answer options of a choice question, the part this module reads.
export interface OptionItem extends QuestionnaireItem {
  answerOption?: { valueCoding?: FhirCoding }[];
}

export const optionCodings = (item: OptionItem | undefined): FhirCoding[] => (item?.answerOption ?? []).flatMap((o) => (o.valueCoding ? [o.valueCoding] : []));

const nonEmpty = (value: string | undefined): value is string => typeof value === 'string' && value.trim() !== '';
const complete = (c: FhirCoding): boolean => nonEmpty(c.system) && nonEmpty(c.code);
const key = (display: string | undefined): string => (display ?? '').trim().toLowerCase();

// The answer's coding as the form's option list holds it: a complete coding stays as it is; otherwise the one option with the same display (trimmed,
// case-insensitive) gives its full coding. No option or more than one with that display: the answer stays as it is.
export function normalizeCoding(coding: FhirCoding, options: readonly FhirCoding[]): FhirCoding {
  if (complete(coding) || key(coding.display) === '') return coding;
  const same = options.filter((o) => key(o.display) === key(coding.display));
  const option = same.length === 1 ? same[0] : undefined;
  if (!option) return coding;
  const out: FhirCoding = {};
  if (option.system !== undefined) out.system = option.system;
  if (option.code !== undefined) out.code = option.code;
  if (option.display !== undefined) out.display = option.display;
  return out;
}

// Does the form's option list hold this answer, so that LHC-Forms shows it selected? Options with a code compare by system and code, display-only options
// by display. Call it on a normalised answer: a display-only answer that matched no (or several) coded options is not held.
export function optionHolds(options: readonly FhirCoding[], coding: FhirCoding): boolean {
  return options.some((o) => (o.code !== undefined ? coding.code === o.code && coding.system === o.system : coding.code === undefined && key(coding.display) === key(o.display)));
}

function normalizeAnswers(own: OptionItem, answers: ResponseAnswer[]): ResponseAnswer[] {
  const options = optionCodings(own);
  return answers.map((a) => {
    const copy: ResponseAnswer = { ...a };
    if (a.valueCoding && options.length > 0) copy.valueCoding = normalizeCoding(a.valueCoding, options);
    // A follow-up item of an answer sits under its question, as in the form.
    if (a.item) copy.item = normalizeItems(own.item, a.item);
    return copy;
  });
}

function normalizeItems(known: QuestionnaireItem[] | undefined, list: ResponseItem[] | undefined): ResponseItem[] {
  return (list ?? []).map((item) => {
    const own = known?.find((q) => q.linkId === item.linkId) as OptionItem | undefined;
    const copy: ResponseItem = { ...item };
    if (!own) return copy;
    if (item.answer) copy.answer = normalizeAnswers(own, item.answer);
    if (item.item) copy.item = normalizeItems(own.item, item.item);
    return copy;
  });
}

// A new response, the input is not changed. Items the form does not have are left as they are.
export function normalizeCodings<R extends QuestionnaireResponse>(form: Pick<FhirQuestionnaire, 'item'> | null | undefined, response: R): R {
  return { ...response, item: normalizeItems(form?.item, response.item) };
}
