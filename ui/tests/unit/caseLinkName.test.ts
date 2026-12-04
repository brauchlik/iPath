import { describe, expect, it } from 'vitest';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';

// MOB7 fix round (label in name, WCAG 2.5.3): the accessible name of "‹ Case" must hold its visible word as a word of its own, so that speech input ("tap Fall")
// finds it. A compound ("Fallübersicht") does not count.
const catalogues = { en, de, fr } as Record<string, Record<string, string>>;
const wordIn = (text: string, word: string) => new RegExp(`(^|[^\\p{L}])${word}($|[^\\p{L}])`, 'iu').test(text);

describe('the "‹ Case" link', () => {
  it.each(Object.keys(catalogues))('caseLink_%s_AccessibleNameHoldsTheVisibleWordAsAWord', (locale) => {
    const messages = catalogues[locale] as Record<string, string>;
    const visible = messages['shell.case.backToCase'] as string;
    const label = messages['shell.case.backToCaseLabel'] as string;
    expect(wordIn(label, visible), `"${label}" holds "${visible}"`).toBe(true);
    expect(visible.length, 'the visible text stays short').toBeLessThanOrEqual(6);
  });
});
