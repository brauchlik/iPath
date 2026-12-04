import type { FhirCoding, FhirQuestionnaire, QuestionnaireItem, QuestionnaireResponse, ResponseAnswer, ResponseItem } from './fhir';

// W1: a stored QuestionnaireResponse is untrusted (it holds what a sender typed and may come from a crafted request). Whatever
// reads it (LhcForm before LHC-Forms sees it, responseToText for the case page) gets this cleaned copy, built field by field:
// only the structure of a response survives (items, answers, the value types of FHIR R4), strings capped, numbers checked, links
// only http(s). Every extension, modifierExtension, contained resource, meta, reference and every unknown key is dropped, and a
// `__proto__` key can never be copied because nothing is copied by key.
const maxDepth = 24;
const maxNodes = 20_000;
const maxText = 20_000;
const maxLinkId = 256;
const web = /^https?:\/\//i;
const statuses = new Set(['in-progress', 'completed', 'amended', 'entered-in-error', 'stopped']);

interface Budget {
  nodes: number;
}

const text = (value: unknown, limit = maxText): string | undefined =>
  typeof value === 'string' && value.length <= limit ? value : undefined;

const record = (value: unknown): Record<string, unknown> | null =>
  typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Record<string, unknown>) : null;

function coding(value: unknown): FhirCoding | undefined {
  const source = record(value);
  if (!source) return undefined;
  const result: FhirCoding = {};
  const system = text(source.system, 500);
  const code = text(source.code, 500);
  const display = text(source.display, 1000);
  if (system !== undefined) result.system = system;
  if (code !== undefined) result.code = code;
  if (display !== undefined) result.display = display;
  return Object.keys(result).length ? result : undefined;
}

function quantity(value: unknown): ResponseAnswer['valueQuantity'] {
  const source = record(value);
  if (!source) return undefined;
  const result: NonNullable<ResponseAnswer['valueQuantity']> = {};
  if (typeof source.value === 'number' && Number.isFinite(source.value)) result.value = source.value;
  const unit = text(source.unit, 200);
  const code = text(source.code, 200);
  if (unit !== undefined) result.unit = unit;
  if (code !== undefined) result.code = code;
  return Object.keys(result).length ? result : undefined;
}

function answer(value: unknown, depth: number, budget: Budget): ResponseAnswer | null {
  const source = record(value);
  if (!source || budget.nodes-- <= 0) return null;
  const result: ResponseAnswer = {};
  const valueString = text(source.valueString);
  if (valueString !== undefined) result.valueString = valueString;
  for (const key of ['valueDate', 'valueDateTime', 'valueTime'] as const) {
    const clean = text(source[key], 64);
    if (clean !== undefined) result[key] = clean;
  }

  if (typeof source.valueBoolean === 'boolean') result.valueBoolean = source.valueBoolean;
  if (typeof source.valueInteger === 'number' && Number.isInteger(source.valueInteger)) result.valueInteger = source.valueInteger;
  if (typeof source.valueDecimal === 'number' && Number.isFinite(source.valueDecimal)) result.valueDecimal = source.valueDecimal;
  const uri = text(source.valueUri, 2000);
  if (uri !== undefined && web.test(uri)) result.valueUri = uri;
  const valueCoding = coding(source.valueCoding);
  if (valueCoding) result.valueCoding = valueCoding;
  const valueQuantity = quantity(source.valueQuantity);
  if (valueQuantity) result.valueQuantity = valueQuantity;
  const attachment = record(source.valueAttachment);
  if (attachment) {
    const title = text(attachment.title, 500);
    const url = text(attachment.url, 2000);
    const clean: NonNullable<ResponseAnswer['valueAttachment']> = {};
    if (title !== undefined) clean.title = title;
    if (url !== undefined && web.test(url)) clean.url = url;
    if (Object.keys(clean).length) result.valueAttachment = clean;
  }

  const display = text(record(source.valueReference)?.display, 1000);
  if (display !== undefined) result.valueReference = { display };
  const nested = items(source.item, depth + 1, budget);
  if (nested.length) result.item = nested;
  return result;
}

function items(value: unknown, depth: number, budget: Budget): ResponseItem[] {
  if (!Array.isArray(value) || depth > maxDepth) return [];
  const result: ResponseItem[] = [];
  for (const entry of value) {
    const source = record(entry);
    const linkId = text(source?.linkId, maxLinkId);
    if (!source || !linkId || budget.nodes-- <= 0) continue;
    const item: ResponseItem = { linkId };
    const label = text(source.text, 2000);
    if (label !== undefined) item.text = label;
    if (Array.isArray(source.answer)) {
      const answers = source.answer.map((a) => answer(a, depth + 1, budget)).filter((a): a is ResponseAnswer => a !== null);
      if (answers.length) item.answer = answers;
    }

    const nested = items(source.item, depth + 1, budget);
    if (nested.length) item.item = nested;
    result.push(item);
  }

  return result;
}

export function sanitizeResponse(input: unknown): QuestionnaireResponse {
  const source = record(input) ?? {};
  const budget: Budget = { nodes: maxNodes };
  const status = typeof source.status === 'string' && statuses.has(source.status) ? source.status : 'in-progress';
  return { resourceType: 'QuestionnaireResponse', status, item: items(source.item, 0, budget) } as QuestionnaireResponse;
}

// The stored text of a response as the server sent it (JSON); anything that does not parse is an empty response.
export function parseResponse(json: string): QuestionnaireResponse {
  try {
    return sanitizeResponse(JSON.parse(json) as unknown);
  } catch {
    return sanitizeResponse(null);
  }
}

export function hasAnswers(response: QuestionnaireResponse | null | undefined): boolean {
  const walk = (list: ResponseItem[] | undefined): boolean =>
    (list ?? []).some((item) => (item.answer?.length ?? 0) > 0 || walk(item.item));
  return walk(response?.item);
}

// LHC-Forms' merge throws on a response item the form does not have (a retired form version's item, a crafted response) and then no answer is
// shown at all. So only the items the form has are merged, level by level; follow-up items sit under their question as in the form.
export function pruneToForm(form: Pick<FhirQuestionnaire, 'item'> | null | undefined, response: QuestionnaireResponse): QuestionnaireResponse {
  const prune = (known: QuestionnaireItem[] | undefined, list: ResponseItem[] | undefined): ResponseItem[] => {
    const kept: ResponseItem[] = [];
    for (const item of list ?? []) {
      const own = known?.find((q) => q.linkId === item.linkId);
      if (!own) continue;
      const copy: ResponseItem = { ...item };
      if (item.item) copy.item = prune(own.item, item.item);
      if (item.answer) copy.answer = item.answer.map((a) => (a.item ? { ...a, item: prune(own.item, a.item) } : a));
      kept.push(copy);
    }

    return kept;
  };
  return { ...response, item: prune(form?.item, response.item) };
}
