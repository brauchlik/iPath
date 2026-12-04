// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { cutLines, headerText, suggestedTitle } from '../../src/content/caseHeader';
import { wouldChangeQuestionnaire } from '../../src/questionnaires/siteChange';
import WizardCaseHeader from '../../src/components/WizardCaseHeader.vue';

// WIZ4b: the header of the wizard's last page (R26): the text rule, the title in view and edit mode, and the rule that decides whether a new body site changes the questionnaire.
const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

async function mountHeader(props: { title: string; clinical?: string; summary?: string; asked?: boolean; suggested?: boolean; errorKey?: string }) {
  const title = ref(props.title);
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } });
  const app = createApp({
    render: () => h(WizardCaseHeader, {
      title: title.value, 'onUpdate:title': (value: string) => { title.value = value; }, clinical: props.clinical ?? '', summary: props.summary ?? '',
      asked: props.asked ?? false, suggested: props.suggested ?? false, errorKey: props.errorKey ?? '',
    }),
  });
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await nextTick();
  return { root, title };
}

const q = (root: HTMLElement, id: string) => root.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;

describe('the text under the title', () => {
  it('headerText_ClinicalInformationFirstThenSummaryThenNothing', () => {
    expect(headerText('  Swelling for 3 weeks ', 'Thyroid: nodule')).toEqual({ kind: 'clinical', text: 'Swelling for 3 weeks' });
    expect(headerText('   ', 'Thyroid: nodule')).toEqual({ kind: 'summary', text: 'Thyroid: nodule' });
    expect(headerText('', '')).toEqual({ kind: 'none', text: '' });
  });

  it('cutLines_FiveLinesThenAnEllipsis', () => {
    const six = ['1', '2', '3', '4', '5', '6'].join('\n');
    expect(cutLines(six)).toEqual({ text: '1\n2\n3\n4\n5…', cut: true });
    expect(cutLines('1\n2\n3\n4\n5')).toEqual({ text: '1\n2\n3\n4\n5', cut: false });
  });

  it('cutLines_BlankLinesDoNotCount', () => {
    expect(cutLines('a\n\n\n\n\n\nb')).toEqual({ text: 'a\nb', cut: false });
    expect(cutLines('1\n\n2\n\n3\n\n4\n\n5\n\n6')).toEqual({ text: '1\n2\n3\n4\n5…', cut: true });
  });

  it('suggestedTitle_IsTheSiteNameOrNothing', () => {
    expect(suggestedTitle(' Thyroid gland ')).toBe('Thyroid gland');
    expect(suggestedTitle(null)).toBe('');
    expect(suggestedTitle('')).toBe('');
  });

  it('clinicalInformation_ShowsFiveLinesAndTheFullTextOnDemand', async () => {
    const text = ['a', 'b', 'c', 'd', 'e', 'f', 'g'].join('\n');
    const { root } = await mountHeader({ title: 'T', clinical: text, summary: 'Summary text' });
    expect(q(root, 'header-text')!.textContent).toBe('a\nb\nc\nd\ne…');
    expect(q(root, 'header-text')!.getAttribute('data-kind')).toBe('clinical');
    q(root, 'header-more')!.click();
    await nextTick();
    expect(q(root, 'header-text')!.textContent).toBe(text);
    expect(q(root, 'header-more')!.textContent).toContain('Show less');
  });

  it('noClinicalInformation_ShowsTheSummaryText', async () => {
    const { root } = await mountHeader({ title: 'T', clinical: ' ', summary: 'Thyroid: nodule, 3 cm' });
    expect(q(root, 'header-text')!.textContent).toBe('Thyroid: nodule, 3 cm');
    expect(q(root, 'header-text')!.getAttribute('data-kind')).toBe('summary');
    expect(q(root, 'header-more')).toBeNull();
  });

  it('bothEmpty_NoSecondLine', async () => {
    const { root } = await mountHeader({ title: 'T' });
    expect(q(root, 'header-text')).toBeNull();
  });
});

describe('the title', () => {
  it('withATitle_ShowsItWithAPencilAndTheButtonOpensTheField', async () => {
    const { root, title } = await mountHeader({ title: 'My case' });
    expect(q(root, 'header-title')!.textContent).toBe('My case');
    expect(q(root, 'header-title-input')).toBeNull();
    q(root, 'header-title-edit')!.click();
    await nextTick();
    const input = q(root, 'header-title-input') as HTMLInputElement;
    expect(input.value).toBe('My case');
    input.value = 'Renamed';
    input.dispatchEvent(new Event('input'));
    q(root, 'header-title-done')!.click();
    await nextTick();
    expect(title.value).toBe('Renamed');
    expect(q(root, 'header-title')!.textContent).toBe('Renamed');
  });

  it('asked_FieldIsOpenWithTheHintForASuggestion_AndDoneNeedsATitle', async () => {
    const { root, title } = await mountHeader({ title: 'Thyroid gland', asked: true, suggested: true });
    expect((q(root, 'header-title-input') as HTMLInputElement).value).toBe('Thyroid gland');
    expect(q(root, 'header-title-hint')!.textContent).toBe('Please check the suggested title');
    title.value = '';
    await nextTick();
    q(root, 'header-title-done')!.click();
    await nextTick();
    expect(q(root, 'header-title-input')).not.toBeNull(); // an empty title does not leave the field
  });

  it('askedWithoutASuggestion_EmptyFieldNoHint', async () => {
    const { root } = await mountHeader({ title: '', asked: true });
    expect((q(root, 'header-title-input') as HTMLInputElement).value).toBe('');
    expect(q(root, 'header-title-hint')).toBeNull();
  });

  it('error_ShowsAtTheField', async () => {
    const { root } = await mountHeader({ title: '', asked: true, errorKey: 'shell.wizard.titleNeeded' });
    expect(q(root, 'header-title-error')!.textContent).toBe('Please give the case a title before it is published.');
  });
});

describe('would the body site change the questionnaire (R25b)', () => {
  const forms = (...ids: string[]) => ids.map((questionnaireId) => ({ questionnaireId }));
  it.each([
    ['no answers, another form offered', [], ['b'], false],
    ['no answers, nothing offered', [], [], false],
    ['answers, the same form still offered', ['a'], ['a'], false],
    ['answers, the same form offered among others', ['a'], ['b', 'a'], false],
    ['answers, another form offered', ['a'], ['b'], true],
    ['answers, nothing offered (the answered form stays)', ['a'], [], false],
    ['answers on two forms, one of them not offered', ['a', 'b'], ['a'], true],
  ])('%s', (_name, answered, offered, expected) => {
    expect(wouldChangeQuestionnaire(answered, forms(...offered))).toBe(expected);
  });
});
