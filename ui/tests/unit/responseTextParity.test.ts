import { readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';
import { formText } from '../../src/questionnaires/formText';
import type { TextMode, TextWords } from '../../src/questionnaires/responseToText';

// NOTIF4: the new-case mail's description is built on the server (ResponseText.cs) from the same rules as the case page (formText). This test and the C# test
// ResponseTextParityTests read the SAME file, test/fixtures/case-text/parity.json: inputs and the page's output. A change to the page's text rules that is not carried to the
// server (or the other way round) fails one of the two. To regenerate the expected values after a deliberate change of the page's rules: PARITY_WRITE=1 npx vitest run responseTextParity.
const file = resolve(__dirname, '../../../test/fixtures/case-text/parity.json');

interface Case {
  name: string;
  questionnaire: unknown;
  response: unknown;
  rawResponse: string | null;
  mode: TextMode;
  language: string;
  templates: { language: string; text: string }[];
  expected?: { text: string; mode: TextMode; count: number; groups: { group: string | null; rows: { question: string; answer: string }[] }[] };
}

interface Fixture {
  words?: Record<string, TextWords>;
  cases: Case[];
}

const locales: Record<string, Record<string, string>> = { en, de, fr };
const wordsOf = (language: string): TextWords => ({
  yes: locales[language]!['questionnaire.text.yes']!,
  no: locales[language]!['questionnaire.text.no']!,
  attachment: locales[language]!['questionnaire.text.attachment']!,
});

const run = (c: Case) => {
  const result = formText(
    { questionnaire: JSON.stringify(c.questionnaire), response: c.rawResponse ?? JSON.stringify(c.response), textMode: c.mode, templates: c.templates },
    c.language,
    wordsOf(c.language),
  );
  return { text: result.text, mode: result.mode, count: result.count, groups: result.groups };
};

describe('responseText parity with the server', () => {
  const fixture = JSON.parse(readFileSync(file, 'utf8')) as Fixture;

  if (process.env.PARITY_WRITE === '1') {
    it('writes the expected values', () => {
      fixture.words = { en: wordsOf('en'), de: wordsOf('de'), fr: wordsOf('fr') };
      for (const c of fixture.cases) c.expected = run(c);
      writeFileSync(file, `${JSON.stringify(fixture, null, 1)}\n`);
    });
    return;
  }

  it('words_AreTheLocaleFilesWords', () => {
    expect(fixture.words).toEqual({ en: wordsOf('en'), de: wordsOf('de'), fr: wordsOf('fr') });
  });

  it.each(fixture.cases.map((c) => [c.name, c] as const))('formText_%s_EqualsTheFixture', (_name, c) => {
    expect(c.expected).toBeDefined();
    expect(run(c)).toEqual(c.expected);
  });
});
