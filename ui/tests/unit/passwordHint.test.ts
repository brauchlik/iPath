// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import PasswordField from '../../src/components/PasswordField.vue';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';
import { unflatten } from '../../src/i18n/locale';
import type { PasswordRule } from '../../src/api/types';

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

async function hint(locale: 'en' | 'de' | 'fr', rules: PasswordRule[]) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale, messages: { en: unflatten(en), de: unflatten(de), fr: unflatten(fr) } });
  const app = createApp(PasswordField, { id: 'pw', label: 'Password', autocomplete: 'new-password', rules, modelValue: '' });
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await nextTick();
  return [...root.querySelectorAll('li')].map((li) => li.getAttribute('data-rule') + ':' + (li.firstChild?.textContent ?? '').trim());
}

describe('PasswordField hint', () => {
  it.each([
    ['en', ['length:8+ characters']],
    ['de', ['length:mindestens 8 Zeichen']],
    ['fr', ['length:8 caractères ou plus']],
  ] as const)('hint_OnlyLengthConfigured_%s_ListsOnlyTheLength', async (locale, expected) => {
    expect(await hint(locale, [{ rule: 'length', min: 8 }])).toEqual(expected);
  });

  it.each(['en', 'de', 'fr'] as const)('hint_RelaxedRules_%s_ListsExactlyTheServersRulesWithTheirNumbers', async (locale) => {
    const items = await hint(locale, [{ rule: 'length', min: 9 }, { rule: 'digit' }, { rule: 'uniqueChars', min: 5 }]);

    expect(items.map((i) => i.split(':')[0])).toEqual(['length', 'digit', 'uniqueChars']);
    expect(items[0]).toContain('9');
    expect(items[2]).toContain('5');
  });

  it('hint_NoCharacterRuleConfigured_NeverMentionsOne', async () => {
    const items = await hint('en', [{ rule: 'length', min: 8 }]);

    expect(items.join(' ')).not.toMatch(/upper|lower|digit|symbol/i);
  });
});
