// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, h, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import CaseFormText from '../../src/components/CaseFormText.vue';
import type { CaseResponseRow } from '../../src/api/types';
import type { QuestionnaireResponse } from '../../src/questionnaires/fhir';
import { formText } from '../../src/questionnaires/formText';
import { responseToText, templateBlocks } from '../../src/questionnaires/responseToText';
import { TemplateBlocks } from '../../src/questionnaires/TemplateBlocks';

// TPLMD1: the Markdown of a questionnaire template (strong, em, h3-h5, ul/li, p, br; everything else literal; answers never format), and
// the case page drawing the template's line breaks. Synthetic forms only.
const ids = ['a', 'b', 'c', 'd'];
const questionnaire = { resourceType: 'Questionnaire', item: ids.map((id) => ({ linkId: id, text: id.toUpperCase(), type: 'string' })) };
const respond = (values: Record<string, string>): QuestionnaireResponse => ({
  resourceType: 'QuestionnaireResponse',
  status: 'completed',
  item: Object.entries(values).map(([linkId, value]) => ({ linkId, answer: [{ valueString: value }] })),
} as QuestionnaireResponse);
const words = { yes: 'yes', no: 'no' };

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});
const draw = (component: Parameters<typeof createApp>[0], props: Record<string, unknown>): HTMLElement => {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(component, props) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } })).mount(root);
  mounted.push({ app, root });
  return root;
};

// The page's HTML of a template, and its plain text.
const html = (template: string, values: Record<string, string>): string => {
  const blocks = templateBlocks(template, respond(values), words);
  return blocks ? draw(TemplateBlocks, { blocks }).innerHTML : '';
};
const plain = (template: string, values: Record<string, string>): string => responseToText(questionnaire, respond(values), 'Template', template, words);
const all = { a: 'one', b: 'two', c: 'three', d: 'four' };

describe('template Markdown, the allowed marks', () => {
  it.each([
    ['**bold** {a}', '<p><strong>bold</strong> one</p>'],
    ['*italic* {a}', '<p><em>italic</em> one</p>'],
    ['**{a}** and *{b}*', '<p><strong>one</strong> and <em>two</em></p>'],
    ['**bold *and italic* text**', '<p><strong>bold <em>and italic</em> text</strong></p>'],
    ['# One\n## Two\n### Three', '<h3>One</h3><h4>Two</h4><h5>Three</h5>'],
    ['- {a}\n* {b}', '<ul><li>one</li><li>two</li></ul>'],
    ['**x**\n{a}\n\n{b}', '<p><strong>x</strong><br>one</p><p>two</p>'],
    ['# Title\ntext {a}\n- {b}\nafter', '<h3>Title</h3><p>text one</p><ul><li>two</li></ul><p>after</p>'],
  ])('html_%j_Is_%s', (template, expected) => {
    expect(html(template, all)).toBe(expected);
  });

  it('plainText_RemovesTheMarks_KeepsTheValues', () => {
    expect(plain('# Findings\n**Site:** {a}, *{b}*\n- {c}\n* item {d}', all)).toBe('Findings\nSite: one, two\n- three\n- item four');
    expect(plain('**{a}**', all)).toBe('one');
  });

  it('lines_WithOnlyEmptyAnswers_AreDroppedWhateverTheirMark', () => {
    expect(plain('# Head\n- Item: {a}\n**Bold:** {b}\n- {c}', { c: 'three' })).toBe('Head\n- three');
    expect(html('# Head\n- Item: {a}\n- {c}', { c: 'three' })).toBe('<h3>Head</h3><ul><li>three</li></ul>');
  });

  it('templateWithoutMarks_HasNoBlocks_AndReadsAsBefore', () => {
    expect(templateBlocks('{a}\n{b}\n\n{c}', respond(all), words)).toBeNull();
    expect(plain('{a}\n{b}\n\n\n{c}\n', all)).toBe('one\ntwo\n\nthree');
    // A lone star, a hash without space, four hashes and a dash without space are no marks.
    for (const text of ['5 * 3 * 2', '#tag', '#### four', '-minus', '* ', '-']) {
      expect(templateBlocks(text, respond(all), words)).toBeNull();
      expect(plain(text, all)).toBe(text.trimEnd());
    }
  });
});

describe('template Markdown, everything else stays literal', () => {
  it.each([
    '<script>alert(1)</script>',
    '[link](https://example.test)',
    '![alt](https://example.test/x.png)',
    '| a | b |\n|---|---|',
    '`code` and ```fence```',
    '<img src=x onerror=alert(1)> <b>raw</b>',
  ])('literal_%j', (text) => {
    const template = `**marked**\n${text}`;
    const out = html(template, all);
    expect(out).not.toMatch(/<(script|a|img|table|code|b)[ >]/);
    expect(draw(TemplateBlocks, { blocks: templateBlocks(template, respond(all), words)! }).textContent).toBe(`marked${text.replace(/\n/g, '')}`);
    expect(plain(template, all)).toBe(`marked\n${text}`);
  });
});

describe('template Markdown, values are plain text', () => {
  it.each(['**x**', '# y', '- z', '*i*', '<b>q</b>', '<script>x</script>', 'a * b ** c'])('value_%j_StaysLiteral', (value) => {
    const template = '**Label:** {a}\n- {b}\n# Head\n{a}';
    const values = { a: value, b: value };
    const root = draw(TemplateBlocks, { blocks: templateBlocks(template, respond(values), words)! });
    // Only the template's own marks made elements: 1 strong, 1 ul, 1 li, 1 h3.
    expect(root.querySelectorAll('*:not(p):not(br)')).toHaveLength(4);
    expect(root.querySelectorAll('strong,em,script,b')).toHaveLength(1);
    expect(root.textContent).toContain(value);
    expect(plain(template, values)).toBe(`Label: ${value}\n- ${value}\nHead\n${value}`);
  });

  it('valueWithNewline_StaysInItsLine', () => {
    const template = '- {a}\n{b}';
    const values = { a: 'line1\nline2', b: 'x\r\n\r\ny' };
    expect(plain(template, values)).toBe('- line1 line2\nx y');
    expect(html(template, values)).toBe('<ul><li>line1 line2</li></ul><p>x y</p>');
  });

  it('templateWithTheInternalValueMarks_DoesNotReadThemAsValues', () => {
    // The two private-use characters that carry a value through the parse are dropped from the template itself (the digits stay literal text).
    expect(plain('x\ue0000\ue001 {a}', { a: 'v' })).toBe('x0 v');
    expect(html('**\ue0000\ue001{a}**', { a: 'v' })).toBe('<p><strong>0v</strong></p>');
  });
});

describe('template Markdown, odd input does not throw', () => {
  it.each(['**a', '*a', '***a***', '**a *b* c**', '****', '* * *', '**', '*', '**a*', '*a**b*', '***', '** a **', '**{a}', '*{a}**'])('template_%j', (template) => {
    expect(() => html(template, all)).not.toThrow();
    expect(() => plain(template, all)).not.toThrow();
    // The plain text never keeps a pair of marks the page used.
    const blocks = templateBlocks(template, respond(all), words);
    if (blocks) expect(draw(TemplateBlocks, { blocks }).textContent).toBe(plain(template, all).replace(/- /g, '').replace(/\n/g, ''));
  });

  it('deepNesting_AndLongInput_AreSafe', () => {
    expect(() => html('*a '.repeat(2000) + '*b*', all)).not.toThrow();
    expect(() => html('**a *b **c *d **e*** f*** g**', all)).not.toThrow();
  });

  it('emptyTemplate_GivesNothing', () => {
    expect(templateBlocks('', respond(all), words)).toBeNull();
    expect(templateBlocks('   \n\n', respond(all), words)).toBeNull();
    // A blank template is no template: the answer list reads (as before).
    const read = formText({ questionnaire: JSON.stringify(questionnaire), response: JSON.stringify(respond(all)), textMode: 'Template', templates: [{ language: 'en', text: ' \n' }] }, 'en', words);
    expect(read.mode).toBe('AnswerList');
    expect(read.blocks).toBeNull();
  });
});

describe('the case page draws the template lines (TPLMD1 part 1)', () => {
  const row = (text: string, values: Record<string, string>): CaseResponseRow => ({
    questionnaireId: 'q1', questionnaireName: 'Form', versionId: 'v1', versionNumber: 1, versionStatus: 'Active', textMode: 'Template',
    templates: [{ language: 'en', text }], questionnaire: JSON.stringify(questionnaire), response: JSON.stringify(respond(values)), savedOn: '2026-12-21T10:00:00Z',
  });
  const page = (text: string) => draw(CaseFormText, { rows: [row(text, all)] }).querySelector('[data-testid="form-readable"]')!;

  it('threeLineTemplate_KeepsItsThreeLines_PlainText', () => {
    const el = page('A: {a}\nB: {b}\nC: {c}');
    expect(el.tagName).toBe('P');
    expect(el.classList.contains('formtxt')).toBe(true);
    expect(el.textContent).toBe('A: one\nB: two\nC: three');
    expect(formText({ questionnaire: JSON.stringify(questionnaire), response: JSON.stringify(respond(all)), textMode: 'Template', templates: [{ language: 'en', text: 'A: {a}\nB: {b}\nC: {c}' }] }, 'en', words).text)
      .toBe('A: one\nB: two\nC: three');
  });

  it('threeLineTemplate_WithAMark_KeepsItsThreeLines_AsBreaks', () => {
    const el = page('**A:** {a}\nB: {b}\nC: {c}');
    expect(el.innerHTML).toBe('<p><strong>A:</strong> one<br>B: two<br>C: three</p>');
  });
});
