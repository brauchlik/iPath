// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, defineComponent, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import PasswordField from '../../src/components/PasswordField.vue';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';
import { unflatten } from '../../src/i18n/locale';
import { passwordMismatchKey, repeatProblem } from '../../src/account/passwordRepeat';

describe('repeatProblem', () => {
  it('repeatProblem_Equal_IsNoProblem', () => {
    expect(repeatProblem('Correct-horse-1', 'Correct-horse-1')).toBe('');
  });

  it('repeatProblem_Different_IsTheMismatchKey', () => {
    expect(repeatProblem('Correct-horse-1', 'Correct-horse-2')).toBe(passwordMismatchKey);
  });

  it('repeatProblem_RepeatEmptyButPasswordNot_IsTheMismatchKey', () => {
    expect(repeatProblem('Correct-horse-1', '')).toBe(passwordMismatchKey);
  });

  it('repeatProblem_BothEmpty_IsNoProblem_TheEmptyPasswordHasItsOwnMessage', () => {
    expect(repeatProblem('', '')).toBe('');
  });

  it('repeatProblem_DifferingOnlyInCase_IsTheMismatchKey', () => {
    expect(repeatProblem('Abc', 'abc')).toBe(passwordMismatchKey);
  });
});

describe('locale keys', () => {
  it.each([['en', en], ['de', de], ['fr', fr]] as const)('keys_%s_HaveRepeatAndMismatch', (_locale, messages) => {
    const m = messages as Record<string, string>;
    expect(m['account.password.repeat']).toBeTruthy();
    expect(m[passwordMismatchKey]).toBeTruthy();
  });

  it('keys_English_AreTheAgreedWording', () => {
    expect(en['account.password.repeat']).toBe('Confirm password');
    expect(en['account.password.mismatch']).toBe('The passwords do not match.');
  });
});

describe('PasswordField pair', () => {
  const mounted: { app: App; root: HTMLElement }[] = [];
  afterEach(() => {
    for (const { app, root } of mounted.splice(0)) {
      app.unmount();
      root.remove();
    }
  });

  async function pair() {
    const root = document.createElement('div');
    document.body.append(root);
    const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } });
    const Pair = defineComponent({
      setup() {
        const a = ref('');
        const b = ref('');
        const shown = ref(false);
        return () => h('div', [
          h(PasswordField, { id: 'a', label: 'New', autocomplete: 'new-password', modelValue: a.value, 'onUpdate:modelValue': (v: string) => (a.value = v), visible: shown.value, 'onUpdate:visible': (v: boolean) => (shown.value = v), controls: 'b' }),
          h(PasswordField, { id: 'b', label: 'Repeat', autocomplete: 'new-password', modelValue: b.value, 'onUpdate:modelValue': (v: string) => (b.value = v), visible: shown.value, 'onUpdate:visible': (v: boolean) => (shown.value = v), noToggle: true, error: 'Nope' }),
        ]);
      },
    });
    const app = createApp(Pair);
    app.use(i18n).mount(root);
    mounted.push({ app, root });
    await nextTick();
    return root;
  }

  it('toggle_OneButtonForThePair_ChangesTheTypeOfBothInputs', async () => {
    const root = await pair();
    const inputs = () => [...root.querySelectorAll<HTMLInputElement>('input')].map((i) => i.type);

    expect(root.querySelectorAll('button.eye')).toHaveLength(1);
    expect(inputs()).toEqual(['password', 'password']);
    root.querySelector<HTMLButtonElement>('button.eye')!.click();
    await nextTick();
    expect(inputs()).toEqual(['text', 'text']);
    expect(root.querySelector('button.eye')!.getAttribute('aria-controls')).toBe('a b');
  });

  it('error_OnTheRepeatField_IsShownAtTheFieldAndMarksItInvalid', async () => {
    const root = await pair();

    expect(root.querySelector('#b-error')?.textContent).toBe('Nope');
    expect(root.querySelector('#b')!.getAttribute('aria-invalid')).toBe('true');
    expect(root.querySelector('#a')!.getAttribute('autocomplete')).toBe('new-password');
    expect(root.querySelector('#b')!.getAttribute('autocomplete')).toBe('new-password');
  });
});
