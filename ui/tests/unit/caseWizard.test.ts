import { describe, expect, it } from 'vitest';
import { caseDisplayTitle, caseSummary } from '../../src/content/caseSummary';
import type { QuestionnaireResponse } from '../../src/questionnaires/fhir';
import { caseTypeForSave, chosenForm, formDescription } from '../../src/questionnaires/formChoice';

// WIZ3: the pieces of the one case wizard that are not the page flow (that is e2e/wiz3.spec.ts). The server decides what may be published
// (FormsWizardTests); here: the questionnaire pick, the case-type rule and the summary line.
describe('the form page shows', () => {
  // The server's order (nearest level, then admin order); the wizard keeps it and the first is the default.
  const forms = [{ questionnaireId: 'first' }, { questionnaireId: 'second' }];

  it.each([
    [null, 'first'],
    ['second', 'second'],
    ['gone', 'first'],
  ])('chosenForm_pick%j_is%j', (pick, expected) => {
    expect(chosenForm(forms, pick)?.questionnaireId ?? null).toBe(expected);
  });

  it('chosenForm_NoMatch_NoForm', () => {
    expect(chosenForm([], null)).toBeNull();
  });

  it('formDescription_PlainTextOfTheFhirDescriptionOnly', () => {
    expect(formDescription(JSON.stringify({ description: 'Size,\n  duration' }))).toBe('Size, duration');
    expect(formDescription(JSON.stringify({ description: 7 }))).toBe('');
    expect(formDescription('not json')).toBe('');
  });
});

describe('the case type: the first page stays unless the questionnaire defines one', () => {
  const answered = { resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [{ linkId: 'case-type', answer: [{ valueCoding: { code: 'fna' } }] }] } as QuestionnaireResponse;
  const unanswered = { resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [{ linkId: 'case-type', answer: [] }] } as QuestionnaireResponse;
  const otherAnswers = { resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [{ linkId: 'age', answer: [{ valueInteger: 61 }] }] } as QuestionnaireResponse;

  it.each([
    ['the questionnaire answers the type: it wins', answered, 'Core biopsy', 'fna'],
    ['the questionnaire answers the type, no chip', answered, null, 'fna'],
    ['the type is asked but not answered: the chip stays', unanswered, 'Core biopsy', 'Core biopsy'],
    ['the questionnaire has no type item: the chip stays', otherAnswers, 'Core biopsy', 'Core biopsy'],
    ['no questionnaire: the chip', null, 'Core biopsy', 'Core biopsy'],
    ['nothing at all', null, null, null],
  ])('caseTypeForSave_%s', (_, response, chips, expected) => {
    expect(caseTypeForSave(response, chips)).toBe(expected);
  });
});

describe('the summary line of the last page', () => {
  it.each([
    [{ title: 'Cervical node, 34 y', siteName: 'Thyroid', caseType: 'FNA' }, 'Cervical node, 34 y'],
    [{ title: '  Padded  ', siteName: '', caseType: '' }, 'Padded'],
    [{ title: '', siteName: 'Thyroid', caseType: 'FNA' }, 'Thyroid · FNA'],
    [{ title: '   ', siteName: 'Thyroid', caseType: '' }, 'Thyroid'],
    [{ title: '', siteName: '', caseType: 'FNA' }, 'FNA'],
    [{ title: '', siteName: '', caseType: '' }, ''],
  ])('caseSummary_%j', (parts, expected) => {
    expect(caseSummary(parts)).toBe(expected);
  });
});

describe('the title shown for a case that may have none', () => {
  const t = (key: string) => (key === 'shell.wizard.untitled' ? '(untitled draft)' : 'Untitled case');

  it.each([
    [{ title: 'Node', state: 'Published' }, 'Node'],
    [{ title: '', state: 'Published', bodySiteTitle: 'Thyroid', caseType: 'FNA' }, 'Thyroid · FNA'],
    [{ title: '', state: 'Published', caseType: 'FNA' }, 'FNA'],
    [{ title: '', state: 'Published' }, 'Untitled case'],
    [{ title: null }, 'Untitled case'],
    [{ title: '', state: 'Draft' }, '(untitled draft)'],
  ])('caseDisplayTitle_%j_is_%s', (c, expected) => {
    expect(caseDisplayTitle(c, t)).toBe(expected);
  });
});
