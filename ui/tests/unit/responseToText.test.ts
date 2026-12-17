import { describe, expect, it } from 'vitest';
import type { FhirQuestionnaire, QuestionnaireResponse, ResponseAnswer } from '../../src/questionnaires/fhir';
import { placeholders, questionnaireLanguage, responseToText, templateFor, unknownPlaceholders } from '../../src/questionnaires/responseToText';

// The readable text of a filled-in form (mockup 16, the maintainer 6 Nov). Synthetic forms only.
const form: FhirQuestionnaire = {
  resourceType: 'Questionnaire',
  item: [
    { linkId: 'mat', text: 'Material', type: 'choice' },
    { linkId: 'age', text: 'Age', type: 'integer' },
    {
      linkId: 'sym', text: 'Symptoms', type: 'group',
      item: [
        { linkId: 'sym.pain', text: 'Pain', type: 'boolean', item: [{ linkId: 'sym.pain.dur', text: 'Duration', type: 'string' }] },
        { linkId: 'sym.sweat', text: 'Night sweat', type: 'boolean' },
        { linkId: 'sym.fever', text: 'Fever', type: 'boolean' },
        { linkId: 'sym.other', text: 'Other', type: 'string' },
      ],
    },
    { linkId: 'lab', text: 'Blood count', type: 'group', item: [{ linkId: 'lab/hb', text: 'Hb', type: 'quantity' }] },
    { linkId: 'node', text: 'Lymph node', type: 'group', repeats: true, item: [{ linkId: 'node.site', text: 'Site', type: 'string' }] },
  ],
};

const filled: QuestionnaireResponse = {
  item: [
    { linkId: 'mat', text: 'Material', answer: [{ valueCoding: { code: 'core', display: 'Core biopsy' } }, { valueCoding: { code: 'fna', display: 'FNA' } }] },
    { linkId: 'age', text: 'Age', answer: [{ valueInteger: 54 }] },
    {
      linkId: 'sym', text: 'Symptoms',
      item: [
        { linkId: 'sym.pain', text: 'Pain', answer: [{ valueBoolean: true, item: [{ linkId: 'sym.pain.dur', text: 'Duration', answer: [{ valueString: '3 weeks' }] }] }] },
        { linkId: 'sym.sweat', text: 'Night sweat', answer: [{ valueBoolean: true }] },
        { linkId: 'sym.fever', text: 'Fever', answer: [{ valueBoolean: false }] },
        { linkId: 'sym.other', text: 'Other', answer: [{ valueString: '' }] },
      ],
    },
    { linkId: 'lab', text: 'Blood count', item: [{ linkId: 'lab/hb', text: 'Hb', answer: [{ valueQuantity: { value: 12.5, unit: 'g/dL' } }] }] },
    { linkId: 'node', text: 'Lymph node', item: [{ linkId: 'node.site', text: 'Site', answer: [{ valueString: 'neck' }] }] },
    { linkId: 'node', text: 'Lymph node', item: [{ linkId: 'node.site', text: 'Site', answer: [{ valueString: 'axilla' }] }] },
  ],
};

describe('responseToText, answer list', () => {
  it('responseToText_AnswerList_OneLinePerAnsweredQuestionInFormOrder', () => {
    expect(responseToText(form, filled, 'AnswerList', null).split('\n')).toEqual([
      'Material: Core biopsy, FNA',
      'Age: 54',
      'Pain: yes',
      'Duration: 3 weeks',
      'Night sweat: yes',
      'Fever: no',
      'Hb: 12.5 g/dL',
      'Site: neck',
      'Site: axilla',
    ]);
  });

  it('responseToText_EmptyAnswers_NeverShow', () => {
    const text = responseToText(form, { item: [{ linkId: 'age', answer: [{ valueString: '' }] }, { linkId: 'mat', answer: [] }, { linkId: 'sym' }] }, 'AnswerList', null);

    expect(text).toBe('');
  });

  it('responseToText_NoResponse_IsEmpty', () => {
    expect(responseToText(form, null, 'AnswerList', null)).toBe('');
  });

  it('responseToText_ItemWithoutTextInTheResponse_TakesTheQuestionnaireText', () => {
    expect(responseToText(form, { item: [{ linkId: 'age', answer: [{ valueInteger: 3 }] }] }, 'AnswerList', null)).toBe('Age: 3');
  });

  it('responseToText_WordsForYesAndNo_AreTheReadersLanguage', () => {
    const text = responseToText(form, { item: [{ linkId: 'sym.fever', text: 'Fieber', answer: [{ valueBoolean: false }] }] }, 'AnswerList', null, { yes: 'ja', no: 'nein' });

    expect(text).toBe('Fieber: nein');
  });

  it('responseToText_VeryLongAnswer_IsKeptWholeOnOneLine', () => {
    const long = `${'word '.repeat(2000)}\nsecond line`;

    const text = responseToText(form, { item: [{ linkId: 'sym.other', text: 'Other', answer: [{ valueString: long }] }] }, 'AnswerList', null);

    expect(text.split('\n')).toHaveLength(1);
    expect(text.length).toBeGreaterThan(10_000);
    expect(text.endsWith('word second line')).toBe(true);
  });
});

describe('responseToText, template', () => {
  it('responseToText_Template_FillsQuestionsAndGroupsInShortForm', () => {
    const template = 'Material: {mat}\nSymptoms: {sym}\nBlood count: {lab}';

    expect(responseToText(form, filled, 'Template', template)).toBe(
      'Material: Core biopsy, FNA\nSymptoms: Pain (3 weeks), Night sweat\nBlood count: Hb 12.5 g/dL',
    );
  });

  it('responseToText_NoInAGroup_IsLeftOut', () => {
    const response: QuestionnaireResponse = { item: [{ linkId: 'sym', item: [{ linkId: 'sym.fever', text: 'Fever', answer: [{ valueBoolean: false }] }] }] };

    expect(responseToText(form, response, 'Template', 'Symptoms: {sym}\nAge {age}')).toBe('');
  });

  it('responseToText_LineWhosePlaceholdersAreAllEmpty_IsDropped', () => {
    const template = 'Patient {age} years\nOther symptoms: {sym.other}\nFixed line\nMixed: {sym.other} {age}';

    expect(responseToText(form, filled, 'Template', template)).toBe('Patient 54 years\nFixed line\nMixed: 54');
  });

  it('responseToText_RepeatedItems_AllShow', () => {
    expect(responseToText(form, filled, 'Template', 'Nodes: {node}\nSites: {node.site}')).toBe('Nodes: Site neck; Site axilla\nSites: neck; axilla');
  });

  it('responseToText_UnknownPlaceholder_StaysEmptyAndItsLineIsDropped', () => {
    expect(responseToText(form, filled, 'Template', 'Age {age}\nGone {not.there}')).toBe('Age 54');
  });

  it('responseToText_LinkIdWithSlash_IsFilled', () => {
    expect(responseToText(form, filled, 'Template', 'Hb {lab/hb}')).toBe('Hb 12.5 g/dL');
  });

  it('responseToText_MissingTemplate_IsTheAnswerList', () => {
    expect(responseToText(form, filled, 'Template', null)).toBe(responseToText(form, filled, 'AnswerList', null));
    expect(responseToText(form, filled, 'Template', '  \n ')).toBe(responseToText(form, filled, 'AnswerList', null));
  });

  it('responseToText_PlaceholderTextThatLooksLikeMarkup_IsReturnedAsPlainText', () => {
    const response: QuestionnaireResponse = { item: [{ linkId: 'sym.other', answer: [{ valueString: '<img src=x onerror=alert(1)>' }] }] };

    const text = responseToText(form, response, 'Template', '<b>Other</b>: {sym.other} {<script>}');

    // "{<script>}" is a placeholder the form does not have: empty, as any unknown one.
    expect(text).toBe('<b>Other</b>: <img src=x onerror=alert(1)>');
  });

  it('responseToText_BlankLinesOfTheTemplate_StayAsOneParagraphBreak', () => {
    expect(responseToText(form, filled, 'Template', '\nAge {age}\n\n\n\nMaterial {mat}\n\n')).toBe('Age 54\n\nMaterial Core biopsy, FNA');
  });
});

describe('template separators (TPLLANG1)', () => {
  const q = { item: ['sex', 'age', 'side'].map((linkId) => ({ linkId, type: 'string' })) };
  const answers = (...ids: string[]) => ({ item: ids.map((linkId) => ({ linkId, answer: [{ valueString: { sex: 'Female', age: '68 years', side: 'Left' }[linkId] }] })) });
  const read = (template: string, ...ids: string[]) => responseToText(q, answers(...ids), 'Template', template);

  it.each([
    ['{sex}, {age}, {side}', ['sex', 'age', 'side'], 'Female, 68 years, Left'],
    ['{sex}, {age}, {side}', ['sex', 'side'], 'Female, Left'],
    ['{sex}, {age}, {side}', ['sex'], 'Female'],
    ['{sex}, {age}, {side}', ['age', 'side'], '68 years, Left'],
    ['{sex}, {age}, {side}', ['side'], 'Left'],
    ['{sex} · {age} ; {side}', ['sex', 'side'], 'Female ; Left'],
    ['Side: {side}, {age}', ['age'], 'Side: 68 years'],
    ['{sex} and {age}', ['sex'], 'Female and'],
  ])('template_%s_Answered%j_Reads_%s', (template, ids, expected) => {
    expect(read(template, ...ids)).toBe(expected);
  });

  it('template_LabelLineWithOnlyEmptyPlaceholders_IsDropped_AllEmptyLineToo', () => {
    expect(read('Head\nSymptoms: {side}\n{sex}, {age}\nTail', 'sex')).toBe('Head\nFemale\nTail');
    expect(read('Head\nSymptoms: {side}\n{sex}, {age}\nTail')).toBe('Head\nTail');
  });
});

describe('templates and placeholders', () => {
  it('templateFor_FormWithoutLanguage_ReadersLanguageIsPickedOrNull', () => {
    const templates = [{ language: 'de', text: 'Alter {age}' }, { language: 'fr', text: '  ' }, { language: 'en', text: 'Age {age}' }];

    expect(templateFor(templates, 'de')).toBe('Alter {age}');
    expect(templateFor(templates, 'en', null)).toBe('Age {age}');
    // Two usable templates and none of the reader's language: none.
    expect(templateFor(templates, 'fr')).toBeNull();
    // Exactly one usable template: that one, whoever reads.
    expect(templateFor([{ language: 'de', text: 'Alter {age}' }, { language: 'fr', text: '  ' }], 'en')).toBe('Alter {age}');
    expect(templateFor([], 'en')).toBeNull();
  });

  it('templateFor_FormLanguage_BeatsTheReadersLanguage', () => {
    const templates = [{ language: 'en', text: 'Age {age}' }, { language: 'de', text: 'Alter {age}' }];

    expect(templateFor(templates, 'en', 'de')).toBe('Alter {age}');
    expect(templateFor(templates, 'fr', 'de')).toBe('Alter {age}');
    expect(templateFor(templates, 'de', 'en')).toBe('Age {age}');
    // The primary subtag counts, in any case.
    expect(templateFor(templates, 'en', 'de-CH')).toBe('Alter {age}');
    expect(templateFor(templates, 'en', 'DE')).toBe('Alter {age}');
  });

  it('templateFor_FormWithLanguageButNoMatch_OnlyTemplateOrNull', () => {
    expect(templateFor([{ language: 'en', text: 'Age {age}' }], 'de', 'de')).toBe('Age {age}');
    expect(templateFor([{ language: 'en', text: 'Age {age}' }, { language: 'de', text: '  ' }], 'de', 'de')).toBe('Age {age}');
    expect(templateFor([{ language: 'en', text: 'Age {age}' }, { language: 'fr', text: 'Âge {age}' }], 'de', 'de')).toBeNull();
    // A blank template of the form's language does not count as a match.
    expect(templateFor([{ language: 'de', text: ' ' }, { language: 'en', text: 'Age {age}' }, { language: 'fr', text: 'Âge {age}' }], 'de', 'de')).toBeNull();
  });

  it('questionnaireLanguage_Tolerant_NullWhenMissingOrNotAString', () => {
    expect(questionnaireLanguage({ language: 'de-CH' })).toBe('de-CH');
    expect(questionnaireLanguage({ language: ' de ' })).toBe('de');
    for (const bad of [{}, { language: 42 }, { language: ' ' }, { language: '-CH' }, null, 'de', undefined]) expect(questionnaireLanguage(bad)).toBeNull();
  });

  it('unknownPlaceholders_IdsNotInTheForm_AreListedOnce', () => {
    expect(unknownPlaceholders('{age} {old} {lab/hb} {old} {node.site}', form)).toEqual(['old']);
  });

  it('placeholders_EveryLinkIdOfTheForm_RoundTripsFromChipToPlaceholder', () => {
    const ids = ['mat', 'sym.pain.dur', 'lab/hb', '/1.2/3', 'a-b_c', 'Ä1'];
    const template = ids.map((id) => `{${id}}`).join(' ');

    expect(placeholders(template)).toEqual(ids);
  });
});

// QTEXT2: a coded yes / no answer reads like valueBoolean. Synthetic data only.
describe('responseToText, coded yes / no / unknown answers', () => {
  const coded = (code: string, display: string) => ({ valueCoding: { system: 'http://snomed.info/sct', code, display } });
  const yes = [coded('373066001', 'Yes'), { valueCoding: { display: 'ja' } }, { valueCoding: { display: 'OUI' } }, { valueCoding: { display: ' Sì ' } }, { valueCoding: { code: '373066001' } }];
  const no = [coded('373067005', 'No'), { valueCoding: { display: 'Nein' } }, { valueCoding: { display: 'non' } }, { valueCoding: { code: '373067005' } }];
  const res = (...answer: ResponseAnswer[][]): QuestionnaireResponse => ({
    item: [{ linkId: 'sym', text: 'Symptoms', item: answer.map((a, i) => ({ linkId: ['sym.pain', 'sym.sweat', 'sym.fever'][i]!, text: ['Pain', 'Night sweat', 'Fever'][i]!, answer: a })) }],
  });
  const template = 'Symptoms: {sym}\nPain: {sym.pain}';

  it.each(yes)('yes_%j_ReadsLikeBooleanTrue', (answer) => {
    const r = res([answer]);
    expect(responseToText(form, r, 'Template', template)).toBe(responseToText(form, res([{ valueBoolean: true }]), 'Template', template));
    expect(responseToText(form, r, 'Template', template)).toBe('Symptoms: Pain\nPain: yes');
    expect(responseToText(form, r, 'Summary', null)).toBe('Symptoms: Pain');
  });

  it.each(no)('no_%j_ReadsLikeBooleanFalse', (answer) => {
    const r = res([answer], [{ valueBoolean: true }]);
    expect(responseToText(form, r, 'Template', 'Symptoms: {sym}')).toBe('Symptoms: Night sweat');
    expect(responseToText(form, r, 'Summary', null)).toBe(responseToText(form, res([{ valueBoolean: false }], [{ valueBoolean: true }]), 'Summary', null));
    expect(responseToText(form, res([answer]), 'Summary', null, { yes: 'ja', no: 'nein' })).toBe('Symptoms: Pain (nein)');
  });

  it('unknown_StaysAsItWas', () => {
    const r = res([{ valueCoding: { code: 'unknown', display: 'Unknown' } }]);
    expect(responseToText(form, r, 'Summary', null)).toBe('Symptoms: Pain: Unknown');
    expect(responseToText(form, r, 'Template', 'Symptoms: {sym}')).toBe('Symptoms: Pain Unknown');
  });

  it('aRealCodedValue_AndAMultiAnswerWithOne_AreUnchanged', () => {
    const site = { valueCoding: { code: 'core', display: 'Core biopsy' } };
    expect(responseToText(form, res([site]), 'Summary', null)).toBe('Symptoms: Core biopsy');
    expect(responseToText(form, res([coded('373066001', 'Yes'), site]), 'Summary', null)).toBe('Symptoms: Yes, Core biopsy');
    expect(responseToText(form, res([coded('373066001', 'Yes'), coded('373067005', 'No')]), 'Summary', null)).toBe('Symptoms: Pain, Pain (no)');
  });

  it('booleans_StillWork', () => {
    expect(responseToText(form, filled, 'Summary', null).split('\n')).toContain('Symptoms: Pain (Duration: 3 weeks), Night sweat, Fever (no)');
  });
});
