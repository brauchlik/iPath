import { describe, expect, it } from 'vitest';
import type { FhirQuestionnaire, QuestionnaireResponse, ResponseItem } from '../../src/questionnaires/fhir';
import { formText } from '../../src/questionnaires/formText';
import { cutText, isLeftOut, readableText, responseToText, summaryTextLimit } from '../../src/questionnaires/responseToText';

// QPREV1: the Summary text mode, one line per section. Synthetic forms only (example.org).
const form: FhirQuestionnaire = {
  resourceType: 'Questionnaire',
  item: [
    { linkId: 'sym', text: 'Symptoms', type: 'group' },
    { linkId: 'lab', text: 'Blood count', type: 'group' },
    { linkId: 'hist', text: 'History', type: 'group' },
    { linkId: 'empty', text: 'Nothing here', type: 'group' },
  ],
};

const bool = (linkId: string, text: string, value: boolean, kids: ResponseItem[] = []): ResponseItem => ({ linkId, text, answer: [{ valueBoolean: value, ...(kids.length ? { item: kids } : {}) }] });
const group = (linkId: string, text: string, item: ResponseItem[]): ResponseItem => ({ linkId, text, item });
const response = (...item: ResponseItem[]): QuestionnaireResponse => ({ item });
const summary = (r: QuestionnaireResponse) => responseToText(form, r, 'Summary', null).split('\n');
const noInfo = { system: 'https://example.org/CodeSystem/test', code: 'no-information-provided', display: 'No information provided' };

describe('isLeftOut: the one rule, leave out only what was not answered', () => {
  it.each([
    ['no answer item', undefined, true],
    ['an empty string', { valueString: '' }, true],
    ['a blank string', { valueString: '   ' }, true],
    ['an empty coding', { valueCoding: {} }, true],
    ['the explicit unanswered option (code)', { valueCoding: noInfo }, true],
    ['the explicit unanswered option (display only, German)', { valueCoding: { display: 'Keine Angabe' } }, true],
    ['an explicit no', { valueBoolean: false }, false],
    ['an explicit yes', { valueBoolean: true }, false],
    ['the answer "Unknown" (a statement, not a missing answer)', { valueCoding: { code: 'unknown', display: 'Unknown' } }, false],
    ['a value', { valueString: 'neck' }, false],
    ['a zero', { valueInteger: 0 }, false],
  ] as const)('isLeftOut_%s', (_name, answer, expected) => {
    expect(isLeftOut(answer)).toBe(expected);
  });
});

describe('Summary', () => {
  it('summary_OneLinePerSection_SectionsWithNothingLeftAreDropped', () => {
    const r = response(
      group('sym', 'Symptoms', [bool('s1', 'Night sweat', true), bool('s2', 'Fever', true)]),
      group('lab', 'Blood count', [{ linkId: 'l1', text: 'Note', answer: [{ valueString: '' }] }, { linkId: 'l2', text: 'Cell type', answer: [{ valueCoding: noInfo }] }]),
      group('hist', 'History', [{ linkId: 'h1', text: 'Material', answer: [{ valueCoding: { display: 'Core biopsy' } }, { valueCoding: { display: 'FNA' } }] }]),
      group('empty', 'Nothing here', []),
    );
    expect(summary(r)).toEqual(['Symptoms: Night sweat, Fever', 'History: Core biopsy, FNA']);
  });

  it('summary_NoAnswerItemEmptyValueUnansweredOptionExplicitNoAndValue_OnlyTheLastTwoShow', () => {
    const r = response(group('sym', 'Symptoms', [
      { linkId: 'a', text: 'No answer item' },
      { linkId: 'b', text: 'Empty value', answer: [{ valueString: '' }] },
      { linkId: 'c', text: 'Unanswered option', answer: [{ valueCoding: noInfo }] },
      bool('d', 'Fever', false),
      { linkId: 'e', text: 'Site', answer: [{ valueCoding: { display: 'Neck' } }] },
    ]));
    expect(summary(r)).toEqual(['Symptoms: Fever (no), Neck']);
  });

  it('summary_BooleanWithChildren_IsLabelAndDetailInBrackets', () => {
    const r = response(group('sym', 'Symptoms', [
      bool('p', 'Pain', true, [
        { linkId: 'p.d', text: 'Duration', answer: [{ valueString: '3 weeks' }] },
        bool('p.n', 'Night pain', true),
        { linkId: 'p.x', text: 'Side', answer: [{ valueCoding: { display: 'Left' } }, { valueCoding: noInfo }] },
      ]),
      bool('w', 'Weight loss', true),
    ]));
    expect(summary(r)).toEqual(['Symptoms: Pain (Duration: 3 weeks, Night pain, Side: Left), Weight loss']);
  });

  it('summary_OneQuantityChild_IsNotLabelled', () => {
    const r = response(group('sym', 'Symptoms', [
      bool('w', 'Weight loss', true, [{ linkId: 'w.q', text: 'Amount', answer: [{ valueQuantity: { value: 88, unit: 'kg' } }] }]),
    ]));
    expect(summary(r)).toEqual(['Symptoms: Weight loss (88 kg)']);
  });

  it('summary_SeveralQuantityChildren_AreLabelled', () => {
    const r = response(group('sym', 'Symptoms', [
      bool('w', 'Swelling', true, [
        { linkId: 'w.h', text: 'Height', answer: [{ valueQuantity: { value: 3, unit: 'cm' } }] },
        { linkId: 'w.w', text: 'Width', answer: [{ valueQuantity: { value: 5, unit: 'cm' } }] },
      ]),
    ]));
    expect(summary(r)).toEqual(['Symptoms: Swelling (Height 3 cm, Width 5 cm)']);
  });

  it('summary_QuantityQuestion_NamesItsValue', () => {
    const r = response(group('lab', 'Blood count', [{ linkId: 'hb', text: 'Hb', answer: [{ valueQuantity: { value: 12.5, unit: 'g/dL' } }] }]));
    expect(summary(r)).toEqual(['Blood count: Hb 12.5 g/dL']);
  });

  it('summary_LongFreeText_IsCutAtAWordInTheSummaryAndWholeInTheAnswerList', () => {
    const long = Array.from({ length: 60 }, (_, i) => `word${i}`).join(' ');
    const r = response(group('hist', 'History', [{ linkId: 'c', text: 'Comment', answer: [{ valueString: long }] }]));
    const line = summary(r)[0]!;
    expect(line.startsWith('History: Comment: word0 word1')).toBe(true);
    expect(line.endsWith('…')).toBe(true);
    expect(line.length).toBeLessThan('History: Comment: '.length + summaryTextLimit + 2);
    expect(line).not.toContain(long);
    expect(line.slice(0, -1).endsWith(' ')).toBe(false);
    expect(/word\d+…$/.test(line)).toBe(true); // never in the middle of a word
    expect(responseToText(form, r, 'AnswerList', null)).toBe(`Comment: ${long}`);
  });

  it('cutText_ShortTextStays_NoSpaceIsCutHard', () => {
    expect(cutText('short text')).toBe('short text');
    expect(cutText('x'.repeat(300))).toBe(`${'x'.repeat(summaryTextLimit)}…`);
  });

  it('summary_ItemsOutsideAnyGroup_CollectInOneLineWithoutSectionName', () => {
    const r = response({ linkId: 'age', text: 'Age', answer: [{ valueInteger: 54 }] }, group('sym', 'Symptoms', [bool('s', 'Fever', true)]));
    expect(summary(r)).toEqual(['Age: 54', 'Symptoms: Fever']);
  });

  it('summary_TextThatLooksLikeMarkup_StaysPlainText', () => {
    const r = response(group('hist', 'History', [{ linkId: 'c', text: 'Comment', answer: [{ valueString: '<b>x</b> <img src=x onerror=1>' }] }]));
    expect(summary(r)).toEqual(['History: Comment: <b>x</b> <img src=x onerror=1>']);
  });

  it('summary_NoResponse_IsEmpty', () => {
    expect(responseToText(form, null, 'Summary', null)).toBe('');
  });

  it('summary_ExplicitNo_ShowsInTheReadersWord', () => {
    expect(responseToText(form, response(group('sym', 'Symptoms', [bool('f', 'Fieber', false)])), 'Summary', null, { yes: 'ja', no: 'nein' })).toBe('Symptoms: Fieber (nein)');
  });
});

describe('the three modes through formText, Template unchanged', () => {
  const questionnaire = JSON.stringify({ resourceType: 'Questionnaire', item: [{ linkId: 'sym', text: 'Symptoms', type: 'group' }] });
  const answers = response(group('sym', 'Symptoms', [bool('p', 'Pain', true, [{ linkId: 'd', text: 'Duration', answer: [{ valueString: '3 weeks' }] }]), bool('f', 'Fever', false)]));
  const templates = [{ language: 'en', text: 'Seen with {sym}.' }, { language: 'fr', text: 'Vu avec {sym}.' }];
  const words = { yes: 'yes', no: 'no' };
  const read = (textMode: string, language = 'en') => formText({ questionnaire, response: answers, textMode: textMode as 'Summary', templates }, language, words);

  it('formText_Summary_IsTheSummaryAndTheGroupedListStaysForShowAllAnswers', () => {
    const result = read('Summary');
    expect(result).toMatchObject({ mode: 'Summary', usesTemplate: false, text: 'Symptoms: Pain (Duration: 3 weeks), Fever (no)', count: 3 });
    expect(result.groups[0]!.rows.map((x) => x.question)).toEqual(['Pain', 'Duration', 'Fever']);
  });

  it('formText_AnswerList_IsTheAnswerList', () => {
    expect(read('AnswerList')).toMatchObject({ mode: 'AnswerList', text: 'Pain: yes\nDuration: 3 weeks\nFever: no' });
  });

  it('formText_Template_IsUnchanged_AndNoTemplateInTheReadersLanguageGivesTheAnswerList', () => {
    expect(read('Template')).toMatchObject({ mode: 'Template', usesTemplate: true, text: 'Seen with Pain (3 weeks).' });
    expect(read('Template', 'de')).toMatchObject({ mode: 'AnswerList', usesTemplate: false });
  });

  it('formText_UnknownModeOfALaterServer_IsTheAnswerList', () => {
    expect(read('SomethingNew')).toMatchObject({ mode: 'AnswerList' });
  });

  it('readableText_SummaryWithNothingLeft_IsEmptyAndTheCaseHasNoFormCard', () => {
    const onlyUnanswered = response(group('sym', 'Symptoms', [{ linkId: 'x', text: 'Site', answer: [{ valueCoding: noInfo }] }, { linkId: 'y', text: 'Size', answer: [{ valueQuantity: { unit: 'cm' } }] }]));
    expect(readableText(null, onlyUnanswered, 'Summary', null)).toEqual({ mode: 'Summary', text: '', blocks: null });
    // The grouped list and the count use the same test, so nothing is counted: CaseFormText draws no card for count 0.
    expect(formText({ questionnaire, response: onlyUnanswered, textMode: 'Summary', templates: [] }, 'en', words)).toMatchObject({ text: '', count: 0, groups: [] });
  });

  it('formText_SummaryOfAStoredResponse_GoesThroughParseResponseFirst', () => {
    const stored = JSON.stringify({ resourceType: 'QuestionnaireResponse', status: 'completed', extension: [{ url: 'https://example.org/x' }], item: [{ linkId: 'sym', text: 'Symptoms', item: [{ linkId: 'c', text: 'Comment', answer: [{ valueString: '<script>1</script>' }], extension: [{ url: 'https://example.org/y' }] }] }] });
    expect(formText({ questionnaire, response: stored, textMode: 'Summary', templates: [] }, 'en', words).text).toBe('Symptoms: Comment: <script>1</script>');
    expect(formText({ questionnaire, response: '{no', textMode: 'Summary', templates: [] }, 'en', words)).toMatchObject({ text: '', count: 0 });
  });
});

describe('Summary, review fixes', () => {
  it('summary_FollowUpValues_CarryTheirQuestionExceptBooleansAndASingleQuantity', () => {
    const r = response(group('sym', 'Symptoms', [
      bool('f', 'Fever', true, [
        { linkId: 'f.t', text: 'Temperature', answer: [{ valueQuantity: { value: 38.5, unit: '°C' } }] },
        { linkId: 'f.s', text: 'Since', answer: [{ valueDate: '2026-01-02' }] },
      ]),
      { linkId: 'c', text: 'Comment', answer: [{ valueString: 'itchy' }], item: [{ linkId: 'c.d', text: 'Detail', answer: [{ valueString: 'at night' }] }] },
    ]));
    expect(summary(r)).toEqual(['Symptoms: Fever (38.5 °C, Since: 2026-01-02), Comment: itchy, Detail: at night']);
  });

  it('summary_UnknownAnswers_AreLabelledOtherCodedAnswersStayBare', () => {
    const unknown = { code: 'unknown', display: 'Unknown' };
    const r = response(group('hist', 'Clinical', [
      { linkId: 'a', text: 'Family history', answer: [{ valueCoding: unknown }] },
      { linkId: 'b', text: 'Previous surgery', answer: [{ valueCoding: { display: 'Unbekannt' } }] },
      { linkId: 'c', text: 'Side', answer: [{ valueCoding: { display: 'Left' } }] },
    ]));
    expect(summary(r)).toEqual(['Clinical: Family history: Unknown, Previous surgery: Unbekannt, Left']);
  });

  it('isLeftOut_RecognitionIsTolerant', () => {
    expect(isLeftOut({ valueQuantity: { unit: 'g/dL' } })).toBe(true);
    expect(isLeftOut({ valueQuantity: { value: 0, unit: 'g/dL' } })).toBe(false);
    expect(isLeftOut({ valueCoding: { display: 'Non  renseigné' } })).toBe(true);
    expect(isLeftOut({ valueCoding: { display: 'Non renseigne\u0301' } })).toBe(true); // NFD
    expect(isLeftOut({ valueCoding: { display: 'No\u00a0information provided' } })).toBe(true); // NBSP
    expect(isLeftOut({ valueCoding: { display: '', code: 'core' } })).toBe(false);
    expect(isLeftOut({ valueAttachment: { url: 'https://example.org/a.pdf' } })).toBe(false);
  });

  it('summary_CodingWithEmptyDisplay_ShowsItsCode_AttachmentWithoutTitle_ShowsTheWord', () => {
    const r = response(group('hist', 'History', [
      { linkId: 'a', text: 'Material', answer: [{ valueCoding: { display: '', code: 'core' } }] },
      { linkId: 'b', text: 'Report', answer: [{ valueAttachment: {} }] },
    ]));
    expect(summary(r)).toEqual(['History: core, Report: attachment']);
    expect(responseToText(form, r, 'Summary', null, { yes: 'ja', no: 'nein', attachment: 'Anhang' })).toContain('Report: Anhang');
  });

  it('summary_ExplicitNoWithAnsweredChildren_ShowsThem_RepeatedAnswersOnce_BooleanAndQuantityBoth', () => {
    const r = response(group('sym', 'Symptoms', [
      bool('p', 'Pain', false, [bool('p.n', 'Night pain', true)]),
      { linkId: 'x', text: 'Site', answer: [{ valueString: 'neck' }, { valueString: 'neck' }] },
      { linkId: 'm', text: 'Mass', answer: [{ valueBoolean: true }, { valueQuantity: { value: 3, unit: 'cm' } }] },
    ]));
    expect(summary(r)).toEqual(['Symptoms: Pain (no, Night pain), Site: neck, Mass, Mass 3 cm']);
  });

  it('summary_EmptyItemText_UsesTheLinkIdNotAnEmptyLabel', () => {
    const r = response(group('__proto__', '', [{ linkId: 'constructor', text: '', answer: [{ valueString: 'x' }] }]));
    expect(summary(r)).toEqual(['__proto__: constructor: x']);
  });

  it('cutText_ByCodePoints_NoLoneSurrogate_AndEveryTextAndOneLineAreCapped', () => {
    const cut = cutText(`${'a'.repeat(119)}😀😀 tail`, 120);
    expect(cut).toBe(`${'a'.repeat(119)}😀…`);
    expect(/[\ud800-\udbff](?![\udc00-\udfff])/.test(cut)).toBe(false);
    const hostile = response(group('sym', 'S'.repeat(500), Array.from({ length: 80 }, (_, i) => (
      { linkId: `q${i}`, text: `Question ${i} ${'t'.repeat(300)}`, answer: [{ valueCoding: { display: `Answer ${'d'.repeat(300)}` } }] }
    ))));
    const [line, ...rest] = summary(hostile);
    expect(rest).toEqual([]);
    expect(Array.from(line!).length).toBeLessThanOrEqual(600);
    expect(line!.endsWith('…')).toBe(true);
    expect(Array.from(summary(response(group('sym', 'Sec', [{ linkId: 'a', text: 'Q', answer: [{ valueCoding: { display: 'd'.repeat(300) } }] }])))[0]!).length).toBeLessThan(140);
  });
});
