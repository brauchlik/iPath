// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import AutoGrowTextarea from '../../src/components/AutoGrowTextarea.vue';
import BodySiteSelect from '../../src/components/BodySiteSelect.vue';
import { growTo } from '../../src/content/autoGrow';

describe('growTo (R30)', () => {
  const base = { paddingY: 18, borderY: 2, borderBox: true, lineHeight: 20, maxLines: 12 };

  it('GrowTo_FewLines_TakesTheContentHeightWithoutScrollbar', () => {
    expect(growTo({ ...base, scrollHeight: 38 })).toEqual({ height: 40, scrolls: false });
  });

  it('GrowTo_MoreThanMaxLines_CapsAndScrolls', () => {
    expect(growTo({ ...base, scrollHeight: 20 * 30 + 18 })).toEqual({ height: 20 * 12 + 18 + 2, scrolls: true });
  });

  it('GrowTo_ContentBox_LeavesPaddingOutOfTheHeight', () => {
    expect(growTo({ ...base, borderBox: false, scrollHeight: 38 })).toEqual({ height: 20, scrolls: false });
  });
});

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => { for (const { app, root } of mounted.splice(0)) { app.unmount(); root.remove(); } });

function mount(render: () => ReturnType<typeof h>) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: { 'shell.caseEdit.bodySiteClear': 'Remove' } }, missingWarn: false, fallbackWarn: false });
  const app = createApp({ render });
  app.use(i18n);
  app.mount(root);
  mounted.push({ app, root });
  return root;
}

describe('AutoGrowTextarea (R30)', () => {
  it('AutoGrowTextarea_Mounted_IsOneLineHighWithItsAttributes', () => {
    const text = ref('stored');
    const root = mount(() => h(AutoGrowTextarea, { id: 'edit-text', modelValue: text.value, 'onUpdate:modelValue': (v: string) => { text.value = v; } }));
    const box = root.querySelector('textarea')!;
    expect(box.id).toBe('edit-text');
    expect(box.rows).toBe(1);
    expect(box.value).toBe('stored');
  });

  it('AutoGrowTextarea_Typing_UpdatesTheModel', async () => {
    const text = ref('');
    const root = mount(() => h(AutoGrowTextarea, { modelValue: text.value, 'onUpdate:modelValue': (v: string) => { text.value = v; } }));
    const box = root.querySelector('textarea')!;
    box.value = 'one\ntwo';
    box.dispatchEvent(new Event('input'));
    await nextTick();
    expect(text.value).toBe('one\ntwo');
  });
});

describe('the body site clear icon (R30)', () => {
  function site(code: string | null, readOnly = false) {
    const model = ref<string | null>(code);
    const root = mount(() => h(BodySiteSelect, { modelValue: model.value, 'onUpdate:modelValue': (v: string | null) => { model.value = v; }, valueSet: null, readOnly }));
    return { root, model };
  }

  it('BodySiteSelect_SiteChosen_ShowsClearIconThatClears', async () => {
    const { root, model } = site('C18');
    const clear = root.querySelector<HTMLButtonElement>('[data-testid="body-site-clear"]')!;
    expect(clear.getAttribute('aria-label')).toBe('Remove');
    clear.click();
    await nextTick();
    expect(model.value).toBeNull();
    expect(root.querySelector('[data-testid="body-site-clear"]')).toBeNull();
  });

  it('BodySiteSelect_NoSite_NoClearIcon', () => {
    expect(site(null).root.querySelector('[data-testid="body-site-clear"]')).toBeNull();
  });

  it('BodySiteSelect_ReadOnly_NoClearIcon', () => {
    expect(site('C18', true).root.querySelector('[data-testid="body-site-clear"]')).toBeNull();
  });
});
