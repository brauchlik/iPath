import { describe, expect, it } from 'vitest';
import { carryOver } from '../../src/questionnaires/carryOver';
import { planWrites, responseText, type FormState } from '../../src/questionnaires/editAnswers';
import type { FhirQuestionnaire, QuestionnaireItem, QuestionnaireResponse, ResponseItem } from '../../src/questionnaires/fhir';

// UPDQ1: the answers of a retired form version moved to the active one, by linkId; what cannot move is listed, never dropped silently.
const form = (...item: QuestionnaireItem[]): FhirQuestionnaire => ({ resourceType: 'Questionnaire', item });
const q = (linkId: string, text: string, type = 'string', extra: Partial<QuestionnaireItem> = {}): QuestionnaireItem => ({ linkId, text, type, ...extra });
const str = (linkId: string, value: string): ResponseItem => ({ linkId, answer: [{ valueString: value }] });
const response = (...item: ResponseItem[]): QuestionnaireResponse => ({ resourceType: 'QuestionnaireResponse', item });
const coded = (linkId: string, ...codes: string[]): ResponseItem => ({ linkId, answer: codes.map((code) => ({ valueCoding: { system: 's', code, display: code } })) });

describe('carry over by linkId', () => {
  it('carryOver_ItemInBothVersions_Kept', () => {
    const result = carryOver(form(q('a', 'A')), form(q('a', 'A new')), response(str('a', 'x')));
    expect(result.response.item).toEqual([str('a', 'x')]);
    expect(result.dropped).toEqual([]);
  });

  it('carryOver_QuestionGoneInTheNewVersion_ListedWithTheOldText', () => {
    const result = carryOver(form(q('a', 'A'), q('b', 'Old question B')), form(q('a', 'A')), response(str('a', 'x'), str('b', 'y')));
    expect(result.response.item).toEqual([str('a', 'x')]);
    expect(result.dropped).toEqual([{ linkId: 'b', text: 'Old question B', reason: 'gone' }]);
  });

  it('carryOver_NewQuestionInTheNewVersion_StaysEmpty', () => {
    const result = carryOver(form(q('a', 'A')), form(q('a', 'A'), q('n', 'New')), response(str('a', 'x')));
    expect(result.response.item?.map((i) => i.linkId)).toEqual(['a']);
    expect(result.dropped).toEqual([]);
  });

  it('carryOver_ItemWithoutAnswerThatIsGone_NothingListed', () => {
    const result = carryOver(form(q('a', 'A'), q('b', 'B')), form(q('a', 'A')), response(str('a', 'x'), { linkId: 'b' }));
    expect(result.dropped).toEqual([]);
    expect(result.response.item).toEqual([str('a', 'x')]);
  });

  it('carryOver_NothingAnswered_EmptyResponseNothingListed', () => {
    const result = carryOver(form(q('a', 'A')), form(q('a', 'A')), response());
    expect(result).toEqual({ response: response(), dropped: [] });
  });

  it('carryOver_ResponseTextFallback_WhenTheOldFormDoesNotKnowTheItem', () => {
    const result = carryOver(form(), form(), response({ linkId: 'z', text: 'Typed text', answer: [{ valueString: 'x' }] }));
    expect(result.dropped).toEqual([{ linkId: 'z', text: 'Typed text', reason: 'gone' }]);
  });
});

describe('carry over: types and options', () => {
  it('carryOver_TypeChanged_ListedNotCarried', () => {
    const result = carryOver(form(q('a', 'Size', 'string')), form(q('a', 'Size', 'decimal')), response(str('a', '12')));
    expect(result.response.item).toEqual([]);
    expect(result.dropped).toEqual([{ linkId: 'a', text: 'Size', reason: 'type' }]);
  });

  it('carryOver_SameType_Kept', () => {
    const result = carryOver(form(q('a', 'A', 'decimal')), form(q('a', 'A', 'decimal')), response({ linkId: 'a', answer: [{ valueDecimal: 1.5 }] }));
    expect(result.dropped).toEqual([]);
    expect(result.response.item).toHaveLength(1);
  });

  const options = (...codes: string[]) => codes.map((code) => ({ valueCoding: { system: 's', code, display: code } }));

  it('carryOver_CodedAnswerNoLongerAnOption_Listed', () => {
    const before = form(q('c', 'Grade', 'choice', { answerOption: options('1', '2', '3') } as Partial<QuestionnaireItem>));
    const now = form(q('c', 'Grade', 'choice', { answerOption: options('1', '2') } as Partial<QuestionnaireItem>));
    const result = carryOver(before, now, response(coded('c', '3')));
    expect(result.dropped).toEqual([{ linkId: 'c', text: 'Grade', reason: 'option' }]);
    expect(carryOver(before, now, response(coded('c', '2'))).dropped).toEqual([]);
  });

  it('carryOver_ChoiceWithoutInlineOptions_Kept', () => {
    const f = form(q('c', 'Grade', 'choice'));
    expect(carryOver(f, f, response(coded('c', '3'))).dropped).toEqual([]);
  });
});

describe('carry over: groups and repeats', () => {
  const group = (linkId: string, text: string, repeats: boolean, ...item: QuestionnaireItem[]): QuestionnaireItem => ({ linkId, text, type: 'group', repeats, item });
  const gr = (linkId: string, ...item: ResponseItem[]): ResponseItem => ({ linkId, item });

  it('carryOver_NestedItems_FoundByTheLinkIdPath', () => {
    const before = form(group('g', 'G', false, q('a', 'A'), q('b', 'Old B')));
    const now = form(group('g', 'G', false, q('a', 'A')));
    const result = carryOver(before, now, response(gr('g', str('a', 'x'), str('b', 'y'))));
    expect(result.response.item).toEqual([gr('g', str('a', 'x'))]);
    expect(result.dropped).toEqual([{ linkId: 'b', text: 'Old B', reason: 'gone' }]);
  });

  it('carryOver_SameLinkIdUnderAnotherGroup_NotMixedUp', () => {
    const before = form(group('g1', 'G1', false, q('a', 'A in G1')), group('g2', 'G2', false));
    const now = form(group('g1', 'G1', false), group('g2', 'G2', false, q('a', 'A')));
    const result = carryOver(before, now, response(gr('g1', str('a', 'x'))));
    expect(result.dropped).toEqual([{ linkId: 'a', text: 'A in G1', reason: 'gone' }]);
    expect(responseText(result.response)).not.toContain('"x"');
  });

  it('carryOver_GroupGone_EveryAnsweredItemInItListed', () => {
    const before = form(group('g', 'G', false, q('a', 'A in G'), q('b', 'B in G')));
    const result = carryOver(before, form(), response(gr('g', str('a', 'x'), str('b', 'y'))));
    expect(result.dropped.map((d) => d.text)).toEqual(['A in G', 'B in G']);
    expect(result.response.item).toEqual([]);
  });

  it('carryOver_RepeatingGroup_EveryRepeatCarriesItsOwnChildren', () => {
    const before = form(group('g', 'G', true, q('a', 'A'), q('b', 'Old B')));
    const now = form(group('g', 'G', true, q('a', 'A')));
    const result = carryOver(before, now, response(gr('g', str('a', '1'), str('b', 'p')), gr('g', str('a', '2'))));
    expect(result.response.item).toEqual([gr('g', str('a', '1')), gr('g', str('a', '2'))]);
    expect(result.dropped).toEqual([{ linkId: 'b', text: 'Old B', reason: 'gone' }]);
  });

  it('carryOver_GroupNoLongerRepeats_FurtherRepeatsListed', () => {
    const before = form(group('g', 'G', true, q('a', 'A')));
    const now = form(group('g', 'G', false, q('a', 'A')));
    const result = carryOver(before, now, response(gr('g', str('a', '1')), gr('g', str('a', '2'))));
    expect(result.response.item).toEqual([gr('g', str('a', '1'))]);
    expect(result.dropped).toEqual([{ linkId: 'a', text: 'A', reason: 'repeats' }]);
  });

  it('carryOver_QuestionNoLongerRepeats_ManyAnswersListedNotCutDown', () => {
    const before = form(q('m', 'Many', 'string', { repeats: true }));
    const now = form(q('m', 'Many', 'string', { repeats: false }));
    const many: ResponseItem = { linkId: 'm', answer: [{ valueString: 'a' }, { valueString: 'b' }] };
    expect(carryOver(before, now, response(many)).dropped).toEqual([{ linkId: 'm', text: 'Many', reason: 'repeats' }]);
    expect(carryOver(before, form(q('m', 'Many', 'string', { repeats: true })), response(many)).dropped).toEqual([]);
  });

  it('carryOver_FollowUpItemsUnderAnAnswer_CarriedAndCheckedLikeChildren', () => {
    const before = form(q('a', 'A', 'string', { item: [q('f', 'Old follow-up')] }));
    const now = form(q('a', 'A', 'string', { item: [] }));
    const withFollowUp: ResponseItem = { linkId: 'a', answer: [{ valueString: 'x', item: [str('f', 'y')] }] };
    const result = carryOver(before, now, response(withFollowUp));
    expect(result.response.item).toEqual([{ linkId: 'a', answer: [{ valueString: 'x', item: [] }] }]);
    expect(result.dropped).toEqual([{ linkId: 'f', text: 'Old follow-up', reason: 'gone' }]);
  });
});

describe('what Save writes after the update', () => {
  const state = (over: Partial<FormState>): FormState => ({
    questionnaireId: 'a', versionId: 'active', stored: true, baseline: responseText(response(str('a', 'x'))), current: response(str('a', 'x')), ...over,
  });

  it('planWrites_UpdatedWithNothingChanged_SavedOnTheNewVersion', () => {
    expect(planWrites([state({ upgraded: true })], ['a'])).toEqual([{ kind: 'save', questionnaireId: 'a', versionId: 'active', response: response(str('a', 'x')) }]);
  });

  it('planWrites_NotUpdatedAndUnchanged_NothingWritten', () => {
    expect(planWrites([state({})], ['a'])).toEqual([]);
  });
});
