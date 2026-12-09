import type { ApiResult } from '../api/http';
import type { CaseResponseRow, CaseVersion, MatchedForm } from '../api/types';
import type { QuestionnaireResponse } from './fhir';
import { hasAnswers, parseResponse } from './sanitizeResponse';

// EDITQ1: the questionnaire in the case page's edit mode. The wizard's page 3 rules, for a case that already exists:
// - which forms: the forms the server offers for the saved body site, and every form the case has answers on (a stored response opens on the version it
//   was made on, so old answers show on the form they were made on);
// - what Save writes: per form that was shown and changed, its answers (a save), or, when every answer of a stored response was cleared, its removal.
//   Unlike the wizard's page change, a form the person did not touch (or did not open) is never removed.

export interface EditOption {
  questionnaireId: string;
  name: string;
  versionId: string;
  questionnaire: string;
  stored: boolean;
}

// The offered forms first (the server's order), then the stored forms the site no longer offers (they stay writable, rule R4').
export function editOptions(rows: readonly CaseResponseRow[], offered: readonly MatchedForm[]): EditOption[] {
  const option = (form: MatchedForm): EditOption => {
    const row = rows.find((r) => r.questionnaireId === form.questionnaireId);
    return row
      ? { questionnaireId: row.questionnaireId, name: form.name, versionId: row.versionId, questionnaire: row.questionnaire, stored: true }
      : { questionnaireId: form.questionnaireId, name: form.name, versionId: form.versionId, questionnaire: form.questionnaire, stored: false };
  };
  const list = offered.map(option);
  for (const row of rows) {
    if (!list.some((form) => form.questionnaireId === row.questionnaireId)) {
      list.push({ questionnaireId: row.questionnaireId, name: row.questionnaireName, versionId: row.versionId, questionnaire: row.questionnaire, stored: true });
    }
  }

  return list;
}

// What a case opens on: the first form it has answers on, else the first offered one.
export const defaultForm = (options: readonly EditOption[]): string | null => options.find((o) => o.stored)?.questionnaireId ?? options[0]?.questionnaireId ?? null;

// The response as text, the way two responses are compared (questionnaire id to this text is what the editor holds of the server's answers).
export const responseText = (response: QuestionnaireResponse): string => JSON.stringify(response);

export const storedTexts = (rows: readonly CaseResponseRow[]): Record<string, string> =>
  Object.fromEntries(rows.map((row) => [row.questionnaireId, responseText(parseResponse(row.response))]));

// What the editor knows of one form that was shown: `baseline` is what the form showed when it was drawn (LHC-Forms may write a response in a shape of its own,
// so the comparison is with its own first output, never with the stored text), `current` what it holds now.
export interface FormState {
  questionnaireId: string;
  versionId: string;
  stored: boolean;
  baseline: string;
  current: QuestionnaireResponse;
  // UPDQ1: the person moved the answers to the form's newer version and confirmed: Save writes them (on the new version) even when they read the same.
  upgraded?: boolean;
}

export type AnswerWrite =
  | { kind: 'save'; questionnaireId: string; versionId: string; response: QuestionnaireResponse }
  | { kind: 'remove'; questionnaireId: string };

// A form still in `offered` (offered for the site now, or stored) and changed since it was drawn: answers are saved; all answers cleared from a stored
// response: removed; cleared in a form that has nothing stored: nothing to do. A form the (new) site no longer offers and that has no stored answers drops.
export function planWrites(states: readonly FormState[], stillOffered: readonly string[]): AnswerWrite[] {
  const writes: AnswerWrite[] = [];
  for (const state of states) {
    if (!stillOffered.includes(state.questionnaireId) || (!state.upgraded && responseText(state.current) === state.baseline)) continue;
    if (hasAnswers(state.current)) writes.push({ kind: 'save', questionnaireId: state.questionnaireId, versionId: state.versionId, response: state.current });
    else if (state.stored) writes.push({ kind: 'remove', questionnaireId: state.questionnaireId });
  }

  return writes;
}

// A form with answers typed in it (changed since it was drawn) that is no longer offered: Save would drop these answers.
export const droppedForms = (states: readonly FormState[], stillOffered: readonly string[]): string[] =>
  states.filter((s) => !stillOffered.includes(s.questionnaireId) && responseText(s.current) !== s.baseline && hasAnswers(s.current)).map((s) => s.questionnaireId);

// After a conflict: are the answers the server holds still the ones the editor loaded (apart from the forms this very save already wrote)?
// Only then are the files the only thing that changed, and the write may be repeated on the new version.
export function sameStored(rows: readonly CaseResponseRow[], known: Readonly<Record<string, string>>, written: ReadonlySet<string>): boolean {
  const now = storedTexts(rows);
  const ids = new Set([...Object.keys(now), ...Object.keys(known)].filter((id) => !written.has(id)));
  return [...ids].every((id) => now[id] === known[id]);
}

export interface AnswerApi {
  save: (questionnaireId: string, version: number, versionId: string, response: QuestionnaireResponse) => Promise<ApiResult<CaseVersion>>;
  remove: (questionnaireId: string, version: number) => Promise<ApiResult<CaseVersion>>;
  // Asked after a version conflict, with the forms written so far: the case's version when the case and its answers are still what the editor knows
  // (only files changed), else null. Never repeated otherwise: somebody else changed the case, the person reloads.
  retryVersion: (written: ReadonlySet<string>) => Promise<number | null>;
}

export type WriteOutcome =
  | { ok: true; version: number; done: AnswerWrite[] }
  | { ok: false; failure: Extract<ApiResult<CaseVersion>, { ok: false }>; version: number; done: AnswerWrite[] };

// The writes in order, each on the version the one before answered. A conflict is repeated once on the new version when only files changed.
export async function writeAnswers(writes: readonly AnswerWrite[], start: number, api: AnswerApi): Promise<WriteOutcome> {
  let version = start;
  const done: AnswerWrite[] = [];
  for (const write of writes) {
    const run = (at: number) => (write.kind === 'save' ? api.save(write.questionnaireId, at, write.versionId, write.response) : api.remove(write.questionnaireId, at));
    let result = await run(version);
    if (!result.ok && result.code === 'Case.VersionConflict') {
      const again = await api.retryVersion(new Set(done.map((d) => d.questionnaireId)));
      if (again !== null) result = await run(again);
    }

    if (!result.ok) return { ok: false, failure: result, version, done };
    version = result.data.version;
    done.push(write);
  }

  return { ok: true, version, done };
}
