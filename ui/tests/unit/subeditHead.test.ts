// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, h, nextTick, reactive, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import CaseEditHead from '../../src/components/CaseEditHead.vue';
import { editHeadFields, editHeadOf } from '../../src/content/caseEdit';

const mounted: { app: App; root: HTMLElement }[] = [];

function mountHead(details: { title: string; subtitle: string | null; accessionNo: string | null }, subtitleErrorKey = '') {
  const root = document.createElement('div');
  document.body.append(root);
  const head = reactive(editHeadOf(details));
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: { 'shell.wizard.subtitle': 'Subtitle', 'error.Case.SubtitleLength': 'Too long' } }, missingWarn: false, fallbackWarn: false });
  const app = createApp({
    render: () => h(CaseEditHead, {
      title: head.title,
      subtitle: head.subtitle,
      accessionNo: head.accessionNo,
      'onUpdate:title': (value: string) => { head.title = value; },
      'onUpdate:subtitle': (value: string) => { head.subtitle = value; },
      'onUpdate:accessionNo': (value: string) => { head.accessionNo = value; },
      titleErrorKey: '',
      subtitleErrorKey,
    }),
  });
  app.use(i18n);
  app.mount(root);
  mounted.push({ app, root });
  return { root, head };
}

const type = async (input: HTMLInputElement, value: string) => {
  input.value = value;
  input.dispatchEvent(new Event('input'));
  await nextTick();
};

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

describe('the subtitle in the case edit form', () => {
  it('CaseEditHead_Case_PrefilledAndOnTheLineOfTheAccessionNo', () => {
    const { root } = mountHead({ title: 'T', subtitle: 'Colon, biopsy', accessionNo: 'B26.1' });
    const subtitle = root.querySelector<HTMLInputElement>('[data-testid="edit-subtitle"]')!;
    const row = subtitle.closest('.adminrow')!;

    expect(subtitle.value).toBe('Colon, biopsy');
    expect(subtitle.maxLength).toBe(300);
    expect(row.contains(root.querySelector('#edit-accno'))).toBe(true);
  });

  it('CaseEditHead_EditedSubtitle_IsSentTrimmed', async () => {
    const { root, head } = mountHead({ title: 'T', subtitle: 'old', accessionNo: null });

    await type(root.querySelector<HTMLInputElement>('#edit-subtitle')!, '  new one ');

    expect(editHeadFields(head).subtitle).toBe('new one');
  });

  it('CaseEditHead_ClearedSubtitle_SendsEmptyString', async () => {
    const { root, head } = mountHead({ title: 'T', subtitle: 'old', accessionNo: null });

    await type(root.querySelector<HTMLInputElement>('#edit-subtitle')!, '');

    expect(editHeadFields(head).subtitle).toBe('');
  });

  it('editHeadFields_CaseWithoutSubtitle_SendsEmptyStringNotNull', () => {
    expect(editHeadFields(editHeadOf({ title: 'T', subtitle: null, accessionNo: null }))).toEqual({ title: 'T', subtitle: '', accessionNo: null });
  });

  it('CaseEditHead_SubtitleError_IsShown', () => {
    const { root } = mountHead({ title: 'T', subtitle: 'x', accessionNo: null }, 'error.Case.SubtitleLength');

    expect(root.querySelector('#edit-subtitle-err')!.textContent).toBe('Too long');
  });
});
