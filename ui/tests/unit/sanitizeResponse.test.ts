import { describe, expect, it } from 'vitest';
import { caseTypeFromResponse, hasCaseTypeItem } from '../../src/questionnaires/caseType';
import { formText } from '../../src/questionnaires/formText';
import { answerCount, answerGroups } from '../../src/questionnaires/responseToText';
import { hasAnswers, parseResponse, pruneToForm, sanitizeResponse } from '../../src/questionnaires/sanitizeResponse';

// W1: a stored QuestionnaireResponse is untrusted. Synthetic data only; the hostile response is what a crafted request could store.
const hostile = {
  resourceType: 'QuestionnaireResponse',
  status: 'completed',
  id: 'r1',
  meta: { profile: ['https://tracker.example/profile'] },
  contained: [{ resourceType: 'Binary', data: 'AAAA' }],
  extension: [{ url: 'https://tracker.example/ext', valueString: 'x' }],
  questionnaire: 'https://tracker.example/q',
  subject: { reference: 'https://tracker.example/Patient/1' },
  item: [
    {
      linkId: 'a', text: 'Age', extension: [{ url: 'https://tracker.example/i', valueString: 'x' }],
      answer: [{
        valueString: '<img src=x onerror=alert(1)>54',
        valueUri: 'javascript:alert(1)',
        valueAttachment: { title: 'File', url: 'data:text/html,<script>alert(1)</script>', data: 'AAAA', contentType: 'text/html' },
        valueReference: { reference: 'https://tracker.example/Patient/2', display: 'Dr Example' },
        modifierExtension: [{ url: 'https://tracker.example/m', valueString: 'x' }],
        unknown: 1,
      }],
    },
    { linkId: '__proto__', text: 'Polluted', answer: [{ valueString: 'x' }] },
    { text: 'no link id', answer: [{ valueString: 'dropped' }] },
    { linkId: 'b', answer: [{ valueUri: 'https://slides.example.org/1' }, { valueInteger: 1.5 }, { valueDecimal: Number.NaN }, { valueBoolean: 'yes' }] },
  ],
  __proto__polluter: { isAdmin: true },
};

describe('sanitizeResponse', () => {
  it('keeps the structure and drops everything that could load or run', () => {
    const clean = sanitizeResponse(JSON.parse(JSON.stringify(hostile)));

    const text = JSON.stringify(clean);
    expect(Object.keys(clean).sort()).toEqual(['item', 'resourceType', 'status']);
    expect(text).not.toContain('tracker.example');
    expect(text).not.toContain('javascript:');
    expect(text).not.toContain('data:text');
    expect(text).not.toContain('AAAA');
    expect(text).not.toContain('modifierExtension');
    expect(text).not.toContain('dropped');
    expect(clean.item?.map((i) => i.linkId)).toEqual(['a', '__proto__', 'b']);
    expect(clean.item?.[0]?.answer?.[0]).toEqual({
      valueString: '<img src=x onerror=alert(1)>54',
      valueAttachment: { title: 'File' },
      valueReference: { display: 'Dr Example' },
    });
    expect(clean.item?.[2]?.answer).toEqual([{ valueUri: 'https://slides.example.org/1' }, {}, {}, {}]);
  });

  it('never copies a prototype key', () => {
    const polluted = JSON.parse('{"resourceType":"QuestionnaireResponse","__proto__":{"isAdmin":true},"item":[{"linkId":"a","answer":[{"valueString":"x","__proto__":{"isAdmin":true}}]}]}') as unknown;

    const clean = sanitizeResponse(polluted);

    expect(({} as Record<string, unknown>).isAdmin).toBeUndefined();
    expect((clean as Record<string, unknown>).isAdmin).toBeUndefined();
    expect(Object.keys(clean.item?.[0]?.answer?.[0] ?? {})).toEqual(['valueString']);
  });

  it('survives garbage, deep nesting and huge input within a budget', () => {
    expect(sanitizeResponse(null)).toEqual({ resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [] });
    expect(sanitizeResponse('text')).toEqual({ resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [] });
    expect(parseResponse('{not json').item).toEqual([]);
    let deep: Record<string, unknown> = { linkId: 'leaf', answer: [{ valueString: 'x' }] };
    for (let i = 0; i < 5000; i++) deep = { linkId: `n${i}`, item: [deep] };
    const wide = { resourceType: 'QuestionnaireResponse', item: Array.from({ length: 100_000 }, (_, i) => ({ linkId: `w${i}`, answer: [{ valueString: 'x' }] })) };
    const started = performance.now();

    const nested = sanitizeResponse({ resourceType: 'QuestionnaireResponse', item: [deep] });
    const flat = sanitizeResponse(wide);

    expect(performance.now() - started).toBeLessThan(2000);
    expect(JSON.stringify(nested).length).toBeLessThan(10_000);
    expect(flat.item!.length).toBeLessThan(20_001);
  });

  it('says whether anything was answered', () => {
    expect(hasAnswers(sanitizeResponse({ item: [{ linkId: 'a' }] }))).toBe(false);
    expect(hasAnswers(sanitizeResponse({ item: [{ linkId: 'g', item: [{ linkId: 'a', answer: [{ valueString: 'x' }] }] }] }))).toBe(true);
  });
});

describe('caseTypeFromResponse', () => {
  const answered = (linkId: string, answer: Record<string, unknown>) => sanitizeResponse({ item: [{ linkId: 'g', item: [{ linkId, answer: [answer] }] }] });

  it('reads the case-type item anywhere in the form, from the coding or the string', () => {
    expect(caseTypeFromResponse(answered('case-type', { valueCoding: { code: 'biopsy', display: 'Biopsy' } }))).toBe('biopsy');
    expect(caseTypeFromResponse(answered('case-type', { valueString: ' resection ' }))).toBe('resection');
  });

  it('is null without an answer, for other items, and for a code that the case could not store', () => {
    expect(caseTypeFromResponse(null)).toBeNull();
    expect(caseTypeFromResponse(answered('age', { valueString: '54' }))).toBeNull();
    expect(caseTypeFromResponse(answered('case-type', { valueString: 'x'.repeat(51) }))).toBeNull();
    expect(caseTypeFromResponse(answered('case-type', { valueString: '  ' }))).toBeNull();
  });
});

describe('the form text of a case', () => {
  const form = JSON.stringify({
    resourceType: 'Questionnaire',
    item: [
      { linkId: 'patient', text: 'Patient', type: 'group', item: [{ linkId: 'age', text: 'Age', type: 'integer' }, { linkId: 'sex', text: 'Sex', type: 'choice' }] },
      { linkId: 'question', text: 'Question to the group', type: 'string' },
    ],
  });
  const response = {
    item: [
      { linkId: 'patient', item: [{ linkId: 'age', answer: [{ valueInteger: 54 }] }, { linkId: 'sex', answer: [] }] },
      { linkId: 'question', answer: [{ valueString: 'Reactive or lymphoma?' }] },
    ],
  };
  const words = { yes: 'yes', no: 'no' };

  it('groups the answered items under their group; empty answers never show', () => {
    const groups = answerGroups(JSON.parse(form), sanitizeResponse(response), words);

    expect(groups).toEqual([
      { group: 'Patient', rows: [{ question: 'Age', answer: '54' }] },
      { group: null, rows: [{ question: 'Question to the group', answer: 'Reactive or lymphoma?' }] },
    ]);
    expect(answerCount(groups)).toBe(2);
  });

  it('uses the template of the reader language (a form without language), else the answer list; a hostile response stays text', () => {
    // Two templates, none of them German: the form has no language, so the reader's language decides and a German reader gets the answer list.
    const templates = [{ language: 'en', text: '{age}-year-old.\n\nQuestion: {question}\nNothing: {missing}' }, { language: 'fr', text: '{age} ans.' }];
    const hostileResponse = JSON.stringify({ ...response, item: [{ linkId: 'question', answer: [{ valueString: '<script>alert(1)</script>' }] }, ...response.item.slice(0, 1)] });

    const withTemplate = formText({ questionnaire: form, response: JSON.stringify(response), textMode: 'Template', templates }, 'en', words);
    const otherLanguage = formText({ questionnaire: form, response: JSON.stringify(response), textMode: 'Template', templates }, 'de', words);
    const hostileText = formText({ questionnaire: form, response: hostileResponse, textMode: 'AnswerList', templates: [] }, 'en', words);

    expect(withTemplate).toMatchObject({ usesTemplate: true, text: '54-year-old.\n\nQuestion: Reactive or lymphoma?', count: 2 });
    expect(otherLanguage).toMatchObject({ usesTemplate: false });
    expect(otherLanguage.text).toBe('Age: 54\nQuestion to the group: Reactive or lymphoma?');
    expect(hostileText.text).toContain('<script>alert(1)</script>');
    expect(hostileText.groups.flatMap((g) => g.rows).map((r) => r.answer)).toContain('<script>alert(1)</script>');
  });

  it('an unreadable form or response gives no text and no count', () => {
    expect(formText({ questionnaire: '{no', response: '{no', textMode: 'AnswerList', templates: [] }, 'en', words)).toMatchObject({ text: '', count: 0 });
  });
});

describe('the case type follows the form (W1 review S1)', () => {
  const withItem = { item: [{ linkId: 'g', item: [{ linkId: 'case-type' }, { linkId: 'age' }] }] };

  it('knows whether the form asks the case type', () => {
    expect(hasCaseTypeItem(withItem)).toBe(true);
    expect(hasCaseTypeItem({ item: [{ linkId: 'age' }] })).toBe(false);
    expect(hasCaseTypeItem(null)).toBe(false);
  });

  it('a cleared answer reads as no case type', () => {
    const cleared = sanitizeResponse({ item: [{ linkId: 'case-type', answer: [] }, { linkId: 'age', answer: [{ valueInteger: 5 }] }] });

    expect(caseTypeFromResponse(cleared)).toBeNull();
    expect(caseTypeFromResponse(sanitizeResponse({ item: [{ linkId: 'case-type', answer: [{ valueCoding: { code: 'biopsy' } }] }] }))).toBe('biopsy');
  });
});

describe('pruneToForm (the merge of LHC-Forms throws on an item the form lacks)', () => {
  const form = { item: [{ linkId: 'g', item: [{ linkId: 'a' }] }, { linkId: 'q', item: [{ linkId: 'follow' }] }] };

  it('keeps the items the form has, level by level, and drops the rest', () => {
    const response = sanitizeResponse({
      item: [
        { linkId: 'gone', answer: [{ valueString: 'x' }] },
        { linkId: 'g', item: [{ linkId: 'a', answer: [{ valueString: 'kept' }] }, { linkId: 'old', answer: [{ valueString: 'x' }] }] },
        { linkId: 'a', answer: [{ valueString: 'wrong level' }] },
        { linkId: 'q', answer: [{ valueString: 'q', item: [{ linkId: 'follow', answer: [{ valueString: 'f' }] }, { linkId: 'nope' }] }] },
      ],
    });

    const pruned = pruneToForm(form, response);

    expect(pruned.item?.map((i) => i.linkId)).toEqual(['g', 'q']);
    expect(pruned.item?.[0]?.item?.map((i) => i.linkId)).toEqual(['a']);
    expect(pruned.item?.[1]?.answer?.[0]?.item?.map((i) => i.linkId)).toEqual(['follow']);
  });
});
