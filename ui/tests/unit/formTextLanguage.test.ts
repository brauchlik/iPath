import { describe, expect, it } from 'vitest';
import { formText } from '../../src/questionnaires/formText';

// TPLLANG1: the readable text follows the form's language, not the reader's (see also the shared cases "tpllang-*" in responseTextParity).
const questionnaire = (language?: string) => JSON.stringify({ resourceType: 'Questionnaire', ...(language ? { language } : {}), item: [{ linkId: 'age', text: 'Age', type: 'integer' }] });
const response = JSON.stringify({ resourceType: 'QuestionnaireResponse', item: [{ linkId: 'age', answer: [{ valueInteger: 54 }] }] });
const templates = [{ language: 'en', text: 'Age {age}' }, { language: 'de', text: 'Alter {age}' }];
const words = { yes: 'yes', no: 'no' };
const read = (language: string | undefined, reader: string, list = templates) => formText({ questionnaire: questionnaire(language), response, textMode: 'Template', templates: list }, reader, words);

describe('formText template language', () => {
  it('formText_GermanFormEnglishReader_UsesTheGermanTemplate', () => {
    expect(read('de', 'en').text).toBe('Alter 54');
    expect(read('de-CH', 'fr').text).toBe('Alter 54');
  });

  it('formText_GermanFormWithOnlyAnEnglishTemplate_UsesIt', () => {
    expect(read('de', 'de', [templates[0]!]).text).toBe('Age 54');
  });

  it('formText_FormWithoutLanguage_UsesTheReadersLanguage', () => {
    expect(read(undefined, 'de').text).toBe('Alter 54');
    expect(read(undefined, 'en').text).toBe('Age 54');
  });

  it('formText_FormLanguageWithTwoNonMatchingTemplates_FallsBackToTheAnswerList', () => {
    const result = read('fr', 'fr');
    expect(result.mode).toBe('AnswerList');
    expect(result.text).toBe('Age: 54');
  });
});
