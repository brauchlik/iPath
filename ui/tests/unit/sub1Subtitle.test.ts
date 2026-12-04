// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import WizardAdminRow from '../../src/components/WizardAdminRow.vue';

const mounted: { app: App; root: HTMLElement }[] = [];

function mountRow(props: { showSubtitle?: boolean; subtitleErrorKey?: string }, subtitle = ref('')) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: { 'shell.wizard.subtitle': 'Subtitle', 'error.Case.SubtitleLength': 'Too long' } }, missingWarn: false, fallbackWarn: false });
  const accessionNo = ref('');
  const title = ref('T');
  const app = createApp({
    render: () => h(WizardAdminRow, {
      accessionNo: accessionNo.value,
      title: title.value,
      subtitle: subtitle.value,
      'onUpdate:subtitle': (value: string) => { subtitle.value = value; },
      titleErrorKey: '',
      ...props,
    }),
  });
  app.use(i18n);
  app.mount(root);
  mounted.push({ app, root });
  return { root, subtitle };
}

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

describe('the subtitle field of the case form', () => {
  it('WizardAdminRow_GroupWithQuestionnaire_HasNoSubtitleInput', () => {
    const { root } = mountRow({ showSubtitle: false });

    expect(root.querySelector('[data-testid="wizard-subtitle"]')).toBeNull();
  });

  it('WizardAdminRow_GroupWithoutQuestionnaire_OneLineInputOfAtMost300UnderTheTitle', async () => {
    const { root, subtitle } = mountRow({ showSubtitle: true });
    const input = root.querySelector<HTMLInputElement>('[data-testid="wizard-subtitle"]')!;

    input.value = 'Colon, biopsy 2024';
    input.dispatchEvent(new Event('input'));
    await nextTick();

    expect(input.maxLength).toBe(300);
    expect(input.type).toBe('text');
    expect(subtitle.value).toBe('Colon, biopsy 2024');
    expect(root.querySelector('#wz-title')!.compareDocumentPosition(input) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('WizardAdminRow_SubtitleError_IsShownAndDescribesTheInput', () => {
    const { root } = mountRow({ showSubtitle: true, subtitleErrorKey: 'error.Case.SubtitleLength' });
    const input = root.querySelector<HTMLInputElement>('[data-testid="wizard-subtitle"]')!;

    expect(input.getAttribute('aria-invalid')).toBe('true');
    expect(root.querySelector(`#${input.getAttribute('aria-describedby')!}`)!.textContent).toBe('Too long');
  });
});
