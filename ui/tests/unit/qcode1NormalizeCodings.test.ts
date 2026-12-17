import { describe, expect, it } from 'vitest';
import { carryOver } from '../../src/questionnaires/carryOver';
import type { FhirQuestionnaire, QuestionnaireItem, QuestionnaireResponse, ResponseItem } from '../../src/questionnaires/fhir';
import { normalizeCodings } from '../../src/questionnaires/normalizeCodings';

// QCODE1: old display-only answers become the coded options of the form they are merged into (synthetic forms and answers only).
const sys = 'http://example.org/codes';
const yes = { system: sys, code: 'y', display: 'Yes' };
const no = { system: sys, code: 'n', display: 'No' };
const unknown = { system: sys, code: 'u', display: 'Unknown' };
const choice = (linkId: string, text: string, options: { system?: string; code?: string; display: string }[], extra: Partial<QuestionnaireItem> = {}): QuestionnaireItem =>
  ({ linkId, text, type: 'choice', answerOption: options.map((valueCoding) => ({ valueCoding })), ...extra }) as QuestionnaireItem;
const form = (...item: QuestionnaireItem[]): FhirQuestionnaire => ({ resourceType: 'Questionnaire', item });
const answer = (linkId: string, ...codings: { system?: string; code?: string; display?: string }[]): ResponseItem => ({ linkId, answer: codings.map((valueCoding) => ({ valueCoding })) });
const response = (...item: ResponseItem[]): QuestionnaireResponse => ({ resourceType: 'QuestionnaireResponse', item });
const coded = [yes, no, unknown];

describe('normalizeCodings', () => {
  it('normalizeCodings_DisplayOnlyYesNoUnknown_BecomeTheCodedOptions', () => {
    const result = normalizeCodings(
      form(choice('a', 'A', coded), choice('b', 'B', coded), choice('c', 'C', coded)),
      response(answer('a', { display: 'Yes' }), answer('b', { display: 'No' }), answer('c', { display: 'Unknown' })),
    );
    expect(result.item).toEqual([answer('a', yes), answer('b', no), answer('c', unknown)]);
  });

  it('normalizeCodings_CodeWithoutSystem_GetsTheSystem', () => {
    const result = normalizeCodings(form(choice('a', 'A', coded)), response(answer('a', { code: 'y', display: 'Yes' })));
    expect(result.item).toEqual([answer('a', yes)]);
  });

  it('normalizeCodings_AlreadyCompleteCoding_Unchanged', () => {
    // Even when its display differs from the option's: system and code are what LHC-Forms compares.
    const stored = response(answer('a', { system: sys, code: 'n', display: 'Yes' }));
    expect(normalizeCodings(form(choice('a', 'A', coded)), stored).item).toEqual(stored.item);
  });

  it('normalizeCodings_CaseAndSpaceInDisplay_Matches', () => {
    const result = normalizeCodings(form(choice('a', 'A', coded)), response(answer('a', { display: '  yES ' })));
    expect(result.item).toEqual([answer('a', yes)]);
  });

  it('normalizeCodings_NestedItemsAndRepeats_AreNormalised', () => {
    const f = form({ linkId: 'g', text: 'G', type: 'group', repeats: true, item: [choice('a', 'A', coded, { repeats: true })] }, choice('top', 'T', coded, { item: [choice('f', 'F', coded)] }));
    const stored = response(
      { linkId: 'g', item: [answer('a', { display: 'Yes' }, { display: 'No' })] },
      { linkId: 'g', item: [answer('a', { display: 'Unknown' })] },
      { linkId: 'top', answer: [{ valueCoding: { display: 'Yes' }, item: [answer('f', { display: 'No' })] }] },
    );
    const result = normalizeCodings(f, stored);
    expect(result.item).toEqual([
      { linkId: 'g', item: [answer('a', yes, no)] },
      { linkId: 'g', item: [answer('a', unknown)] },
      { linkId: 'top', answer: [{ valueCoding: yes, item: [answer('f', no)] }] },
    ]);
  });

  it('normalizeCodings_NoOrSeveralMatchingOptions_KeptAsItIs', () => {
    const twice = [{ ...yes, code: 'y1' }, { ...yes, code: 'y2' }, no];
    const stored = response(answer('a', { display: 'Maybe' }), answer('b', { display: 'Yes' }));
    expect(normalizeCodings(form(choice('a', 'A', coded), choice('b', 'B', twice)), stored).item).toEqual(stored.item);
  });

  it('normalizeCodings_Input_IsNotChanged', () => {
    const stored = response(answer('a', { display: 'Yes' }));
    const before = JSON.stringify(stored);
    const result = normalizeCodings(form(choice('a', 'A', coded)), stored);
    expect(JSON.stringify(stored)).toBe(before);
    expect(result).not.toBe(stored);
    expect(result.item?.[0]?.answer?.[0]?.valueCoding).not.toBe(coded[0]);
  });

  it('normalizeCodings_ItemTheFormDoesNotHave_Untouched', () => {
    const stored = response(answer('gone', { display: 'Yes' }), { linkId: 's', answer: [{ valueString: 'x' }] });
    expect(normalizeCodings(form(choice('a', 'A', coded)), stored).item).toEqual(stored.item);
  });
});

describe('carryOver with codings', () => {
  const oldForm = form(choice('a', 'A', [{ display: 'Yes' }, { display: 'No' }]), choice('b', 'B', [{ display: 'Yes' }, { display: 'No' }]));

  it('carryOver_OldDisplayOnlyOptionsToNewCodedOptions_KeepsTheAnswer', () => {
    const result = carryOver(oldForm, form(choice('a', 'A', coded), choice('b', 'B', coded)), response(answer('a', { display: 'Yes' }), answer('b', { display: 'no' })));
    expect(result.dropped).toEqual([]);
    expect(result.response.item).toEqual([answer('a', yes), answer('b', no)]);
  });

  it('carryOver_AnswerThatMatchesNoCodedOption_KeptAndListedAsNotCarried', () => {
    const result = carryOver(oldForm, form(choice('a', 'A', [yes, { ...no, display: 'Not at all' }]), choice('b', 'B', coded)), response(answer('a', { display: 'No' }), answer('b', { display: 'Yes' })));
    expect(result.dropped).toEqual([{ linkId: 'a', text: 'A', reason: 'option' }]);
    expect(result.response.item).toEqual([answer('b', yes)]);
  });

  it('carryOver_SeveralOptionsWithTheSameDisplay_ListedAsNotCarried', () => {
    const twice = [{ ...yes, code: 'y1' }, { ...yes, code: 'y2' }, no];
    const result = carryOver(oldForm, form(choice('a', 'A', twice), choice('b', 'B', coded)), response(answer('a', { display: 'Yes' })));
    expect(result.dropped).toEqual([{ linkId: 'a', text: 'A', reason: 'option' }]);
  });

  it('carryOver_CodeWithoutSystemAgainstCodedOptions_GetsTheSystemAndIsCarried', () => {
    const result = carryOver(oldForm, form(choice('a', 'A', coded), choice('b', 'B', coded)), response(answer('a', { code: 'y', display: 'Yes' })));
    expect(result.dropped).toEqual([]);
    expect(result.response.item).toEqual([answer('a', yes)]);
  });
});
