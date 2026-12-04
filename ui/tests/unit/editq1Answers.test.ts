import { describe, expect, it, vi } from 'vitest';
import type { ApiResult } from '../../src/api/http';
import type { CaseResponseRow, CaseVersion, MatchedForm } from '../../src/api/types';
import type { QuestionnaireResponse } from '../../src/questionnaires/fhir';
import {
  defaultForm, editOptions, planWrites, responseText, sameStored, storedTexts, writeAnswers, type AnswerApi, type AnswerWrite, type FormState,
} from '../../src/questionnaires/editAnswers';

// EDITQ1: the questionnaire in the case page's edit mode. What opens, what Save writes (and what it never writes), in which order and on which version.
const response = (...answers: string[]): QuestionnaireResponse =>
  ({ resourceType: 'QuestionnaireResponse', status: 'in-progress', item: answers.map((a, i) => ({ linkId: `q${i}`, answer: [{ valueString: a }] })) }) as QuestionnaireResponse;

const offeredForm = (id: string): MatchedForm => ({ questionnaireId: id, name: `Form ${id}`, versionId: `active-${id}`, versionNumber: 2, textMode: 'AnswerList', templates: [], questionnaire: `{"id":"${id}-active"}` });
const row = (id: string, answers: string[], versionId = `old-${id}`): CaseResponseRow => ({
  questionnaireId: id, questionnaireName: `Stored ${id}`, versionId, versionNumber: 1, versionStatus: 'Retired', textMode: 'AnswerList', templates: [],
  questionnaire: `{"id":"${id}-old"}`, response: JSON.stringify(response(...answers)), savedOn: '2026-12-04T10:00:00Z',
});

describe('which form opens', () => {
  it('editOptions_StoredAnswers_OpenOnTheVersionTheyWereMadeOn', () => {
    const [form] = editOptions([row('a', ['x'])], [offeredForm('a')]);
    expect(form).toMatchObject({ questionnaireId: 'a', versionId: 'old-a', questionnaire: '{"id":"a-old"}', stored: true, name: 'Form a' });
  });

  it('editOptions_NoAnswers_TheOfferedFormEmptyOnItsActiveVersion', () => {
    const options = editOptions([], [offeredForm('a'), offeredForm('b')]);
    expect(options.map((o) => [o.questionnaireId, o.versionId, o.stored])).toEqual([['a', 'active-a', false], ['b', 'active-b', false]]);
  });

  it('editOptions_StoredFormTheSiteNoLongerOffers_StaysWritable', () => {
    const options = editOptions([row('gone', ['x'])], [offeredForm('a')]);
    expect(options.map((o) => o.questionnaireId)).toEqual(['a', 'gone']);
    expect(options[1]).toMatchObject({ name: 'Stored gone', stored: true });
  });

  it.each([
    ['the first stored form wins over the first offered one', [row('b', ['x'])], [offeredForm('a'), offeredForm('b')], 'b'],
    ['nothing stored: the first offered', [], [offeredForm('a'), offeredForm('b')], 'a'],
    ['nothing at all: no form', [], [], null],
  ])('defaultForm_%s', (_, rows, offered, expected) => {
    expect(defaultForm(editOptions(rows, offered))).toBe(expected);
  });
});

describe('what Save writes', () => {
  const state = (over: Partial<FormState> & { current: QuestionnaireResponse }): FormState => ({ questionnaireId: 'a', versionId: 'v1', stored: true, baseline: responseText(response('x')), ...over });
  const ids = ['a', 'b'];

  it('planWrites_Unchanged_NothingIsWritten', () => {
    expect(planWrites([state({ current: response('x') })], ids)).toEqual([]);
  });

  it('planWrites_ChangedAnswer_SavedOnTheFormsOwnVersion', () => {
    expect(planWrites([state({ current: response('y') })], ids)).toEqual([{ kind: 'save', questionnaireId: 'a', versionId: 'v1', response: response('y') }]);
  });

  it('planWrites_FirstAnswersOnAnOfferedForm_Saved', () => {
    expect(planWrites([state({ stored: false, baseline: responseText(response()), current: response('y') })], ids)).toHaveLength(1);
  });

  it('planWrites_AllAnswersClearedOfAStoredForm_Removed', () => {
    expect(planWrites([state({ current: response() })], ids)).toEqual([{ kind: 'remove', questionnaireId: 'a' }]);
  });

  it('planWrites_AnsweredThenClearedOnAFormWithNothingStored_NothingToDo', () => {
    expect(planWrites([state({ stored: false, baseline: responseText(response('x')), current: response() })], ids)).toEqual([]);
  });

  it('planWrites_FormTheNewSiteNoLongerOffers_DropsWithoutAWrite', () => {
    expect(planWrites([state({ questionnaireId: 'gone', current: response('y') })], ids)).toEqual([]);
  });

  it('planWrites_OnlyTheFormsThatChanged_AnotherStoredFormIsNeverRemoved', () => {
    const writes = planWrites([state({ current: response('y') }), state({ questionnaireId: 'b', current: response('x') })], ids);
    expect(writes.map((w) => [w.kind, w.questionnaireId])).toEqual([['save', 'a']]);
  });

  it('planWrites_DirtyCountsAChangedAnswer', () => {
    // "Unsaved changes" is "there is something to write".
    expect(planWrites([state({ current: response('x') })], ids).length > 0).toBe(false);
    expect(planWrites([state({ current: response('x', 'z') })], ids).length > 0).toBe(true);
  });
});

describe('the writes, in order, on the right version', () => {
  const ok = (version: number): ApiResult<CaseVersion> => ({ ok: true, status: 200, data: { id: 'c', version, state: 'Published' } as CaseVersion });
  const conflict: ApiResult<CaseVersion> = { ok: false, status: 409, code: 'Case.VersionConflict', errors: {} };
  const refused: ApiResult<CaseVersion> = { ok: false, status: 422, code: 'Case.ResponseNotTheCaseForm', errors: {} };
  const save = (id: string): AnswerWrite => ({ kind: 'save', questionnaireId: id, versionId: `v-${id}`, response: response('y') });
  const remove = (id: string): AnswerWrite => ({ kind: 'remove', questionnaireId: id });

  function api(results: ApiResult<CaseVersion>[], retry: number | null = null) {
    const calls: string[] = [];
    const next = () => results.shift() ?? ok(99);
    const made: AnswerApi = {
      save: vi.fn(async (id, at, versionId) => { calls.push(`save ${id}@${at} ${versionId}`); return next(); }),
      remove: vi.fn(async (id, at) => { calls.push(`remove ${id}@${at}`); return next(); }),
      retryVersion: vi.fn(async () => retry),
    };
    return { made, calls };
  }

  it('writeAnswers_EachWriteUsesTheVersionTheOneBeforeAnswered', async () => {
    const { made, calls } = api([ok(8), ok(9)]);
    const outcome = await writeAnswers([save('a'), remove('b')], 7, made);
    expect(calls).toEqual(['save a@7 v-a', 'remove b@8']);
    expect(outcome).toMatchObject({ ok: true, version: 9 });
  });

  it('writeAnswers_NothingToWrite_NoCall', async () => {
    const { made, calls } = api([]);
    expect(await writeAnswers([], 7, made)).toMatchObject({ ok: true, version: 7, done: [] });
    expect(calls).toEqual([]);
  });

  it('writeAnswers_ConflictWithOnlyFilesChanged_RepeatedOnceOnTheNewVersion', async () => {
    const { made, calls } = api([conflict, ok(12)], 11);
    const outcome = await writeAnswers([save('a')], 7, made);
    expect(calls).toEqual(['save a@7 v-a', 'save a@11 v-a']);
    expect(outcome).toMatchObject({ ok: true, version: 12 });
  });

  it('writeAnswers_ConflictBecauseSomebodyElseChangedIt_NotRepeated_VersionStays', async () => {
    const { made, calls } = api([conflict], null);
    const outcome = await writeAnswers([save('a')], 7, made);
    expect(calls).toEqual(['save a@7 v-a']);
    expect(outcome).toMatchObject({ ok: false, version: 7, done: [] });
    expect(!outcome.ok && outcome.failure.code).toBe('Case.VersionConflict');
  });

  it('writeAnswers_ARepeatThatConflictsAgain_IsNotRepeatedAgain', async () => {
    const { made, calls } = api([conflict, conflict], 11);
    const outcome = await writeAnswers([save('a')], 7, made);
    expect(calls).toHaveLength(2);
    expect(outcome.ok).toBe(false);
  });

  it('writeAnswers_SecondWriteFails_FirstIsReportedDone_RestIsNotTried', async () => {
    const { made, calls } = api([ok(8), refused, ok(10)]);
    const outcome = await writeAnswers([save('a'), save('b'), save('c')], 7, made);
    expect(calls).toHaveLength(2);
    expect(outcome).toMatchObject({ ok: false, version: 8 });
    expect(outcome.done.map((w) => w.questionnaireId)).toEqual(['a']);
  });

  it('writeAnswers_ARepeatIsAskedWithTheFormsWrittenSoFar', async () => {
    const { made } = api([ok(8), conflict, ok(10)], 9);
    await writeAnswers([save('a'), save('b')], 7, made);
    expect(made.retryVersion).toHaveBeenCalledWith(new Set(['a']));
  });
});

describe('after a conflict: are the stored answers still the editor\'s', () => {
  const known = storedTexts([row('a', ['x']), row('b', ['z'])]);

  it('sameStored_Unchanged_True', () => {
    expect(sameStored([row('a', ['x']), row('b', ['z'])], known, new Set())).toBe(true);
  });

  it('sameStored_SomebodyChangedAnAnswer_False', () => {
    expect(sameStored([row('a', ['other']), row('b', ['z'])], known, new Set())).toBe(false);
  });

  it('sameStored_SomebodyAddedOrRemovedAForm_False', () => {
    expect(sameStored([row('a', ['x']), row('b', ['z']), row('c', ['n'])], known, new Set())).toBe(false);
    expect(sameStored([row('a', ['x'])], known, new Set())).toBe(false);
  });

  it('sameStored_TheFormsThisSaveWroteItself_AreIgnored', () => {
    expect(sameStored([row('a', ['changed by this save']), row('b', ['z'])], known, new Set(['a']))).toBe(true);
    expect(sameStored([row('b', ['z'])], known, new Set(['a']))).toBe(true);
  });
});
