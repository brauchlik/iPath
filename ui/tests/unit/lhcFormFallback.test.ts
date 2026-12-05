// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';

// EDITQ2: what LhcForm does when LHC-Forms refuses to draw the form with its stored answers. LHC-Forms itself is a fake here (jsdom cannot run it).
const draws: { form: unknown }[] = [];
const api = {
  fail: 0, // the next n addFormToPage calls reject
  Util: {
    addFormToPage: (form: unknown) => {
      draws.push({ form });
      if (api.fail > 0) {
        api.fail--;
        return Promise.reject(new Error("Cannot read properties of null (reading 'system')"));
      }

      return Promise.resolve();
    },
    getFormFHIRData: () => ({ resourceType: 'QuestionnaireResponse', status: 'in-progress' }),
    convertFHIRQuestionnaireToLForms: (q: unknown) => ({ converted: q }),
    mergeFHIRDataIntoLForms: (_type: string, _data: unknown, definition: unknown) => ({ merged: definition }),
  },
  LFormsData: { prototype: { _codingsEqual: () => true } },
};
vi.mock('../../src/questionnaires/lforms', async (original) => ({
  ...(await original<typeof import('../../src/questionnaires/lforms')>()),
  loadLForms: () => Promise.resolve(api),
}));
const { default: LhcForm } = await import('../../src/components/LhcForm.vue');

const form = { resourceType: 'Questionnaire', status: 'active', item: [{ linkId: 'lump', text: 'Lump', type: 'string' }] } as never;
const answers = { resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [{ linkId: 'lump', answer: [{ valueString: 'firm' }] }] } as never;
const mounted: App[] = [];

async function mount(withAnswers: boolean) {
  const events: string[] = [];
  const root = document.createElement('div');
  document.body.append(root);
  const handle = { value: null as { response: () => unknown } | null };
  const app = createApp({
    render: () => h(LhcForm, { ref: (r: unknown) => (handle.value = r as { response: () => unknown } | null), questionnaire: form, answers: withAnswers ? answers : null, onReady: () => events.push('ready'), onFailed: () => events.push('failed') }),
  });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } })).mount(root);
  mounted.push(app);
  for (let i = 0; i < 6; i++) await nextTick();
  return { root, events, handle };
}

beforeEach(() => {
  draws.length = 0;
  api.fail = 0;
  for (const app of mounted.splice(0)) app.unmount();
});

describe('LhcForm when the form will not draw with the stored answers', () => {
  it('drawsWithTheAnswers_WhenItCan', async () => {
    const { root, events } = await mount(true);

    expect(draws).toHaveLength(1);
    expect(draws[0]!.form).toHaveProperty('merged');
    expect(events).toEqual(['ready']);
    expect(root.querySelector('.lhcform')!.getAttribute('data-status')).toBe('ready');
  });

  it('refusedWithTheAnswers_DrawsTheBareFormInstead_NotAnError', async () => {
    api.fail = 1;
    const { root, events, handle } = await mount(true);

    expect(draws).toHaveLength(2);
    expect(draws[0]!.form).toHaveProperty('merged');
    expect(draws[1]!.form).not.toHaveProperty('merged');
    expect(events).toEqual(['ready']);
    expect(root.querySelector('.lhcform')!.getAttribute('data-status')).toBe('ready');
    expect(handle.value!.response()).not.toBeNull();
  });

  it('bareFormRefusedToo_IsAnError_NoReady_NothingToRead', async () => {
    api.fail = 2;
    const { root, events, handle } = await mount(true);

    expect(events).toEqual(['failed']);
    expect(root.querySelector('.lhcform')!.getAttribute('data-status')).toBe('error');
    expect(root.querySelector('[role="alert"]')!.textContent).toContain("reading 'system'");
    expect(handle.value!.response()).toBeNull();
  });

  it('noAnswers_AFailureIsNotRetried', async () => {
    api.fail = 1;
    const { events } = await mount(false);

    expect(draws).toHaveLength(1);
    expect(events).toEqual(['failed']);
  });
});
