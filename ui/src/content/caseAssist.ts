import type { AssistResult } from '../api/types';
import type { QuestionnaireResponse, ResponseAnswer, ResponseItem } from '../questionnaires/fhir';

export type { AssistResult };

// AI1b, the pure rules of the case wizard's AI suggestions (the case assist design note (project archive) section 1; the brief's shared page). The server answers
// with a body site, a form and the answers of that form; nothing of it is stored. The wizard prefills what the user has not touched and marks it;
// leaving the page confirms. A field is "untouched" while it is empty or still holds exactly what the AI put there; a user's value is never replaced.

export const maxRuns = 3;
// The free text must hold this many non-blank characters beyond the group's template before run A starts.
export const minTextChars = 30;

export function enoughText(description: string, template: string | null): boolean {
  const own = template && template.trim() ? description.replace(template, '') : description;
  return own.replace(/\s/g, '').length >= minTextChars;
}

export type RunKind = 'A' | 'B' | 'C';

export interface RunCounts {
  started: number;
  ranA: boolean;
  ranB: boolean;
}

// A once, B once (the first image), C whenever the user tries again; at most three runs in all.
export function canStartRun(counts: RunCounts, kind: RunKind): boolean {
  if (counts.started >= maxRuns) return false;
  if (kind === 'A') return !counts.ranA;
  if (kind === 'B') return !counts.ranB;
  return true;
}

// A newer run replaces an older one, so an answer that arrives late (an older run) is dropped.
export const isStale = (appliedSeq: number, seq: number): boolean => seq < appliedSeq;

// ---- answers

const own = (item: ResponseItem): ResponseAnswer[] => (item.answer ?? []).filter((a) => Object.keys(a).some((key) => key !== 'item'));

// What one answer says, as text that survives different spellings of the same value (a coding is its code; the system is not compared).
function answerKey(answer: ResponseAnswer): string {
  if (answer.valueCoding) return `c:${answer.valueCoding.code ?? answer.valueCoding.display ?? ''}`;
  if (answer.valueQuantity) return `q:${answer.valueQuantity.value ?? ''} ${answer.valueQuantity.unit ?? answer.valueQuantity.code ?? ''}`;
  if (answer.valueInteger !== undefined) return `n:${answer.valueInteger}`;
  if (answer.valueDecimal !== undefined) return `n:${answer.valueDecimal}`;
  if (answer.valueBoolean !== undefined) return `b:${answer.valueBoolean}`;
  if (answer.valueDate !== undefined) return `d:${answer.valueDate}`;
  if (answer.valueString !== undefined) return `s:${answer.valueString}`;
  return `o:${JSON.stringify(answer)}`;
}

export const keyOf = (answers: readonly ResponseAnswer[]): string => answers.map(answerKey).sort().join('|');

export interface FlatAnswer {
  linkId: string;
  // The linkIds of the group items around the answer, outermost first.
  path: string[];
  answer: ResponseAnswer[];
}

// Every item that holds an answer, groups and answers' own child items walked through.
export function flatAnswers(response: QuestionnaireResponse | null | undefined): FlatAnswer[] {
  const out: FlatAnswer[] = [];
  const walk = (items: ResponseItem[] | undefined, path: string[]) => {
    for (const item of items ?? []) {
      const answer = own(item);
      if (answer.length > 0) out.push({ linkId: item.linkId, path, answer });
      walk(item.item, [...path, item.linkId]);
      walk(answer.flatMap((a) => a.item ?? []), [...path, item.linkId]);
    }
  };
  walk(response?.item, []);
  return out;
}

export const answerCount = (response: QuestionnaireResponse | null | undefined): number => flatAnswers(response).length;

const answerOf = (response: QuestionnaireResponse | null | undefined, linkId: string): ResponseAnswer[] | null =>
  flatAnswers(response).find((flat) => flat.linkId === linkId)?.answer ?? null;

function withAnswer(items: ResponseItem[], path: string[], linkId: string, answer: ResponseAnswer[]): ResponseItem[] {
  const [group, ...rest] = path;
  if (group === undefined) {
    const found = items.some((item) => item.linkId === linkId);
    return found ? items.map((item) => (item.linkId === linkId ? { ...item, answer } : item)) : [...items, { linkId, answer }];
  }

  const found = items.some((item) => item.linkId === group);
  const base = found ? items : [...items, { linkId: group, item: [] }];
  return base.map((item) => (item.linkId === group ? { ...item, item: withAnswer(item.item ?? [], rest, linkId, answer) } : item));
}

// The response with this answer set (a missing group item is created).
export const setAnswer = (response: QuestionnaireResponse | null | undefined, flat: FlatAnswer): QuestionnaireResponse =>
  ({ resourceType: 'QuestionnaireResponse', item: withAnswer(response?.item ?? [], flat.path, flat.linkId, flat.answer) });

function without(items: ResponseItem[], linkId: string): ResponseItem[] {
  return items
    .filter((item) => item.linkId !== linkId)
    .map((item) => (item.item ? { ...item, item: without(item.item, linkId) } : item))
    .filter((item) => !(item.item !== undefined && item.item.length === 0 && own(item).length === 0));
}

// The response without the answer of this item (a group left empty goes with it).
export const removeAnswer = (response: QuestionnaireResponse | null | undefined, linkId: string): QuestionnaireResponse =>
  ({ resourceType: 'QuestionnaireResponse', item: without(response?.item ?? [], linkId) });

// What the AI put into one form, by linkId: the key of the value (keyOf). A value that is still there unchanged is the AI's and may be replaced.
export type AiMarks = Record<string, string>;

export interface Merged {
  response: QuestionnaireResponse;
  marks: AiMarks;
}

// Which suggestion fills which field: an item without an answer takes the AI's; an item that holds what an earlier run put there takes the
// newer run's value; an item the user answered (or changed) keeps the user's. Marks follow what is still the AI's.
export function mergeAnswers(current: QuestionnaireResponse | null | undefined, previous: AiMarks, incoming: QuestionnaireResponse | null | undefined): Merged {
  let response: QuestionnaireResponse = current ?? { resourceType: 'QuestionnaireResponse', item: [] };
  const marks: AiMarks = {};
  for (const [linkId, key] of Object.entries(previous)) {
    const now = answerOf(response, linkId);
    if (now && keyOf(now) === key) marks[linkId] = key;
  }

  for (const flat of flatAnswers(incoming)) {
    const now = answerOf(response, flat.linkId);
    const replaceable = now === null || previous[flat.linkId] === keyOf(now);
    if (!replaceable) continue;
    response = setAnswer(response, flat);
    marks[flat.linkId] = keyOf(flat.answer);
  }

  return { response, marks };
}

// The answers on the form that are still the AI's, for the box above it.
export const stillAi = (response: QuestionnaireResponse | null | undefined, marks: AiMarks): FlatAnswer[] =>
  flatAnswers(response).filter((flat) => marks[flat.linkId] === keyOf(flat.answer));

export interface AnswerWords {
  yes: string;
  no: string;
}

// A short text of one answer for its chip.
export function answerText(answer: ResponseAnswer[], words: AnswerWords): string {
  return answer
    .map((a) => {
      if (a.valueCoding) return a.valueCoding.display ?? a.valueCoding.code ?? '';
      if (a.valueQuantity) return `${a.valueQuantity.value ?? ''} ${a.valueQuantity.unit ?? ''}`.trim();
      if (a.valueBoolean !== undefined) return a.valueBoolean ? words.yes : words.no;
      return String(a.valueInteger ?? a.valueDecimal ?? a.valueDate ?? a.valueString ?? '');
    })
    .filter((text) => text !== '')
    .join(', ');
}

// ---- body site and form

export interface SiteState {
  // The marked site (the "Selected" line) and the one the AI put there, if it is still there.
  site: string | null;
  aiSite: string | null;
  // The user marked, picked or cleared a site, or the draft already had one: the AI no longer chooses.
  touched: boolean;
  // The AI's site when it could not be preselected, and the one the user hid with its ✕.
  chip: string | null;
  hiddenChip: string | null;
}

export const initialSite = (saved: string | null): SiteState => ({ site: saved, aiSite: null, touched: saved !== null, chip: null, hiddenChip: null });

// A suggestion arrives. An untouched, empty (or still AI-chosen) site takes it and shows the badge; any other site stays and the suggestion is a chip.
// A run that found no site changes nothing.
export function suggestSite(state: SiteState, code: string | null): SiteState {
  if (code === null || code === state.site) return code === null ? state : { ...state, chip: null };
  if (!state.touched && (state.site === null || state.site === state.aiSite)) return { ...state, site: code, aiSite: code, chip: null };
  return { ...state, chip: code };
}

// The user marked, picked or cleared a site.
export const chooseSite = (state: SiteState, code: string | null): SiteState => ({ ...state, site: code, aiSite: null, touched: true, chip: state.chip === code ? null : state.chip });

export const hideChip = (state: SiteState): SiteState => ({ ...state, hiddenChip: state.chip });

export const shownChip = (state: SiteState): string | null => (state.chip !== null && state.chip !== state.hiddenChip && state.chip !== state.site ? state.chip : null);

export const siteIsAi = (state: SiteState): boolean => state.site !== null && state.site === state.aiSite;

export interface FormOption {
  questionnaireId: string;
}

// The pick the page uses: the user's, else the AI's when it is one of the matched forms (else the first, as without AI).
export function pickWithAi(options: readonly FormOption[], pick: string | null, suggested: string | null): string | null {
  return pick ?? (suggested !== null && options.some((form) => form.questionnaireId === suggested) ? suggested : null);
}

// "suggested by AI" after the form title: only where it is a real choice (several forms, the user has not picked, and it is not the default first form).
export const formIsSuggestion = (options: readonly FormOption[], pick: string | null, suggested: string | null): boolean =>
  pick === null && suggested !== null && options.length > 1 && options[0]?.questionnaireId !== suggested && options.some((form) => form.questionnaireId === suggested);

// ---- the AI line

// What the runs found so far: the pieces named in the line.
export interface Found {
  site: boolean;
  form: boolean;
  answers: number;
}

export const nothingFound: Found = { site: false, form: false, answers: 0 };

export const foundIn = (result: AssistResult): Found => ({ site: result.bodySite !== null, form: result.form !== null, answers: answerCount(result.response) });

export const anything = (found: Found): boolean => found.site || found.form || found.answers > 0;

// A newer run adds what it found; its answers replace the older count when it has any.
export const mergeFound = (previous: Found, next: Found): Found => ({
  site: previous.site || next.site,
  form: previous.form || next.form,
  answers: next.answers > 0 ? next.answers : previous.answers,
});

export type LineState =
  | { kind: 'hidden' }
  | { kind: 'running' }
  | { kind: 'found'; found: Found }
  | { kind: 'nothing' }
  | { kind: 'leak' }
  | { kind: 'failed'; canRetry: boolean };

export interface LineInput {
  inflight: number;
  // A run came back with an answer: what the runs found. Null while none has.
  found: Found | null;
  // The last failure when no run has succeeded.
  failure: 'leak' | 'failed' | null;
  started: number;
}

// A failed later run never hides what an earlier one found; a failure line shows only while nothing succeeded.
export function lineOf(input: LineInput): LineState {
  if (input.inflight > 0) return { kind: 'running' };
  if (input.found) return anything(input.found) ? { kind: 'found', found: input.found } : { kind: 'nothing' };
  if (input.failure === 'leak') return { kind: 'leak' };
  if (input.failure === 'failed') return { kind: 'failed', canRetry: input.started < maxRuns };
  return { kind: 'hidden' };
}
