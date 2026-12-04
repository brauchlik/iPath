import { describe, expect, it } from 'vitest';
import {
  answerCount, answerText, canStartRun, chooseSite, enoughText, flatAnswers, foundIn, formIsSuggestion, hideChip, initialSite, isStale, lineOf, mergeAnswers, mergeFound,
  nothingFound, pickWithAi, removeAnswer, shownChip, siteIsAi, stillAi, suggestSite, type AssistResult,
} from '../../src/content/caseAssist';
import type { QuestionnaireResponse } from '../../src/questionnaires/fhir';

// AI1b: which suggestion fills which field, what a newer run may replace, and that a user's choice is never overwritten.
const response = (...items: QuestionnaireResponse['item'] & object): QuestionnaireResponse => ({ resourceType: 'QuestionnaireResponse', item: items });
const size = (value: number) => ({ linkId: 'size', answer: [{ valueInteger: value }] });
const kind = (code: string) => ({ linkId: 'kind', answer: [{ valueCoding: { system: 'urn:x', code, display: code } }] });
const inGroup = (...items: NonNullable<QuestionnaireResponse['item']>) => ({ linkId: 'g1', item: items });

describe('the answers: which suggestion fills which field', () => {
  it('mergeAnswers_EmptyForm_TakesAllSuggestedAnswers', () => {
    const merged = mergeAnswers(null, {}, response(size(8), kind('malignant')));

    expect(flatAnswers(merged.response).map((a) => a.linkId)).toEqual(['size', 'kind']);
    expect(Object.keys(merged.marks).sort()).toEqual(['kind', 'size']);
  });

  it('mergeAnswers_ItemTheUserAnswered_KeepsTheUsersValue', () => {
    const merged = mergeAnswers(response(size(5)), {}, response(size(8), kind('benign')));

    expect(flatAnswers(merged.response)).toMatchObject([{ linkId: 'size', answer: [{ valueInteger: 5 }] }, { linkId: 'kind' }]);
    expect(merged.marks).toEqual({ kind: 'c:benign' });
  });

  it('mergeAnswers_NewerRun_ReplacesWhatAnOlderRunPutThere', () => {
    const first = mergeAnswers(null, {}, response(size(8)));

    const second = mergeAnswers(first.response, first.marks, response(size(9), kind('benign')));

    expect(flatAnswers(second.response)).toMatchObject([{ linkId: 'size', answer: [{ valueInteger: 9 }] }, { linkId: 'kind' }]);
    expect(second.marks).toEqual({ size: 'n:9', kind: 'c:benign' });
  });

  it('mergeAnswers_UserChangedTheAiValue_NewerRunNeverOverwritesIt', () => {
    const first = mergeAnswers(null, {}, response(size(8)));
    const typed = response(size(12));

    const second = mergeAnswers(typed, first.marks, response(size(9)));

    expect(flatAnswers(second.response)[0]?.answer).toEqual([{ valueInteger: 12 }]);
    expect(second.marks).toEqual({});
  });

  it('mergeAnswers_NewerRunFindsLess_KeepsTheEarlierAnswers', () => {
    const first = mergeAnswers(null, {}, response(size(8), kind('benign')));

    const second = mergeAnswers(first.response, first.marks, response(size(8)));

    expect(answerCount(second.response)).toBe(2);
    expect(second.marks).toEqual({ size: 'n:8', kind: 'c:benign' });
  });

  it('mergeAnswers_SameValueSpelledDifferently_StillCountsAsTheAis', () => {
    const first = mergeAnswers(null, {}, response(kind('benign')));
    const reread = response({ linkId: 'kind', answer: [{ valueCoding: { code: 'benign' } }] });

    const second = mergeAnswers(reread, first.marks, response(kind('malignant')));

    expect(flatAnswers(second.response)[0]?.answer[0]?.valueCoding?.code).toBe('malignant');
  });

  it('mergeAnswers_AnswerInAGroup_IsPlacedInsideTheGroupItem', () => {
    const merged = mergeAnswers(response(inGroup({ linkId: 'other', answer: [{ valueString: 'x' }] })), {}, response(inGroup(size(7))));

    expect(merged.response.item).toEqual([inGroup({ linkId: 'other', answer: [{ valueString: 'x' }] }, size(7))]);
  });

  it('mergeAnswers_NothingSuggested_LeavesTheFormAlone', () => {
    const typed = response(size(5));

    const merged = mergeAnswers(typed, {}, null);

    expect(merged.response).toEqual(typed);
    expect(merged.marks).toEqual({});
  });

  it('stillAi_OnlyAnswersThatKeptTheAiValue', () => {
    const marks = { size: 'n:8', kind: 'c:benign' };

    expect(stillAi(response(size(8), kind('malignant')), marks).map((a) => a.linkId)).toEqual(['size']);
  });

  it('removeAnswer_TakesTheItemOut_AndAGroupLeftEmptyWithIt', () => {
    expect(removeAnswer(response(inGroup(size(7)), kind('benign')), 'size').item).toEqual([kind('benign')]);
    expect(removeAnswer(response(inGroup(size(7), kind('benign'))), 'size').item).toEqual([inGroup(kind('benign'))]);
  });

  it('answerText_ReadsEachKind', () => {
    const words = { yes: 'Yes', no: 'No' };

    expect(answerText([{ valueInteger: 8 }], words)).toBe('8');
    expect(answerText([{ valueQuantity: { value: 8, unit: 'mm' } }], words)).toBe('8 mm');
    expect(answerText([{ valueBoolean: false }], words)).toBe('No');
    expect(answerText([{ valueCoding: { code: 'a', display: 'Benign' } }, { valueCoding: { code: 'b' } }], words)).toBe('Benign, b');
  });
});

describe('the body site: a suggestion never replaces the user\'s choice', () => {
  it('suggestSite_NothingMarked_PreselectsAndShowsTheBadge', () => {
    const state = suggestSite(initialSite(null), 'C44.6');

    expect(state).toMatchObject({ site: 'C44.6', aiSite: 'C44.6', chip: null });
    expect(siteIsAi(state)).toBe(true);
  });

  it('suggestSite_SiteSavedWithTheDraft_IsAChip', () => {
    const state = suggestSite(initialSite('C44.1'), 'C44.6');

    expect(state.site).toBe('C44.1');
    expect(shownChip(state)).toBe('C44.6');
    expect(siteIsAi(state)).toBe(false);
  });

  it('suggestSite_UserClearedTheSite_IsAChipNotAPreselection', () => {
    const state = suggestSite(chooseSite(suggestSite(initialSite(null), 'C44.6'), null), 'C50.9');

    expect(state.site).toBeNull();
    expect(shownChip(state)).toBe('C50.9');
  });

  it('suggestSite_NewerRunWhileStillTheAis_ReplacesIt', () => {
    const state = suggestSite(suggestSite(initialSite(null), 'C44'), 'C44.6');

    expect(state).toMatchObject({ site: 'C44.6', aiSite: 'C44.6' });
  });

  it('suggestSite_UserMarkedTheAiSite_ANewerRunOnlyOffersAChip', () => {
    const state = suggestSite(chooseSite(suggestSite(initialSite(null), 'C44'), 'C44'), 'C44.6');

    expect(state.site).toBe('C44');
    expect(siteIsAi(state)).toBe(false);
    expect(shownChip(state)).toBe('C44.6');
  });

  it('suggestSite_RunFoundNoSite_ChangesNothing', () => {
    const before = suggestSite(initialSite(null), 'C44.6');

    expect(suggestSite(before, null)).toBe(before);
  });

  it('hideChip_HidesThatSuggestionOnly', () => {
    const hidden = hideChip(suggestSite(initialSite('C44.1'), 'C44.6'));

    expect(shownChip(hidden)).toBeNull();
    expect(shownChip(suggestSite(hidden, 'C50.9'))).toBe('C50.9');
  });

  it('chooseSite_TheSuggestedCodeItself_ClearsTheChip', () => {
    expect(shownChip(chooseSite(suggestSite(initialSite('C44.1'), 'C44.6'), 'C44.6'))).toBeNull();
  });
});

describe('the form pick', () => {
  const options = [{ questionnaireId: 'first' }, { questionnaireId: 'second' }];

  it.each([
    [null, 'second', 'second'],
    ['first', 'second', 'first'],
    [null, 'gone', null],
    [null, null, null],
  ])('pickWithAi_pick%j_suggested%j_is%j', (pick, suggested, expected) => {
    expect(pickWithAi(options, pick, suggested)).toBe(expected);
  });

  it.each([
    [options, null, 'second', true],
    [options, null, 'first', false],
    [options, 'second', 'second', false],
    [options.slice(0, 1), null, 'first', false],
    [options, null, 'gone', false],
  ])('formIsSuggestion_%#', (list, pick, suggested, expected) => {
    expect(formIsSuggestion(list, pick, suggested)).toBe(expected);
  });
});

describe('the runs', () => {
  const none = { started: 0, ranA: false, ranB: false };

  it('canStartRun_AOnce_BOnce_CWheneverAtMostThree', () => {
    expect(canStartRun(none, 'A')).toBe(true);
    expect(canStartRun({ started: 1, ranA: true, ranB: false }, 'A')).toBe(false);
    expect(canStartRun({ started: 1, ranA: true, ranB: false }, 'B')).toBe(true);
    expect(canStartRun({ started: 2, ranA: true, ranB: true }, 'B')).toBe(false);
    expect(canStartRun({ started: 2, ranA: true, ranB: true }, 'C')).toBe(true);
    expect(canStartRun({ started: 3, ranA: true, ranB: true }, 'C')).toBe(false);
  });

  it('isStale_AnOlderRunArrivingLate_IsDropped', () => {
    expect(isStale(2, 1)).toBe(true);
    expect(isStale(2, 2)).toBe(false);
    expect(isStale(1, 2)).toBe(false);
  });

  it('enoughText_CountsNonBlankCharactersBeyondTheTemplate', () => {
    const template = 'Clinical history:\nMacroscopy:';
    expect(enoughText('x'.repeat(29), null)).toBe(false);
    expect(enoughText('x '.repeat(30), null)).toBe(true);
    expect(enoughText(`${template}\n\n${'y'.repeat(10)}`, template)).toBe(false);
    expect(enoughText(`${template}\n\n${'y'.repeat(30)}`, template)).toBe(true);
  });
});

describe('the AI line', () => {
  const result = (partial: Partial<AssistResult>): AssistResult => ({ source: 'local', bodySite: null, form: null, response: null, imagesUsed: 0, ...partial });

  it('foundIn_CountsSiteFormAndAnswers', () => {
    expect(foundIn(result({ bodySite: { code: 'C44' }, form: { questionnaireId: 'q', versionId: 'v' }, response: response(size(8), kind('a')) }))).toEqual({ site: true, form: true, answers: 2 });
    expect(foundIn(result({}))).toEqual(nothingFound);
  });

  it('mergeFound_ANewerRunWithoutAnswers_KeepsTheEarlierCount', () => {
    const merged = mergeFound({ site: false, form: true, answers: 4 }, { site: true, form: false, answers: 0 });

    expect(merged).toEqual({ site: true, form: true, answers: 4 });
  });

  it.each([
    [{ inflight: 1, found: null, failure: null, started: 1 }, 'running'],
    [{ inflight: 1, found: { site: true, form: false, answers: 0 }, failure: null, started: 2 }, 'running'],
    [{ inflight: 0, found: { site: true, form: false, answers: 0 }, failure: null, started: 1 }, 'found'],
    [{ inflight: 0, found: nothingFound, failure: null, started: 1 }, 'nothing'],
    [{ inflight: 0, found: null, failure: 'leak' as const, started: 1 }, 'leak'],
    [{ inflight: 0, found: null, failure: 'failed' as const, started: 1 }, 'failed'],
    [{ inflight: 0, found: null, failure: null, started: 0 }, 'hidden'],
  ])('lineOf_%#_is%s', (input, expected) => {
    expect(lineOf(input).kind).toBe(expected);
  });

  it('lineOf_FailedLaterRun_NeverHidesWhatAnEarlierOneFound', () => {
    expect(lineOf({ inflight: 0, found: { site: true, form: false, answers: 0 }, failure: 'failed', started: 2 }).kind).toBe('found');
  });

  it('lineOf_Failed_OffersTryAgainWhileRunsAreLeft', () => {
    expect(lineOf({ inflight: 0, found: null, failure: 'failed', started: 2 })).toEqual({ kind: 'failed', canRetry: true });
    expect(lineOf({ inflight: 0, found: null, failure: 'failed', started: 3 })).toEqual({ kind: 'failed', canRetry: false });
  });
});
