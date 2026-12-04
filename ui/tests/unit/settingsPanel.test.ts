// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import SettingsPanel from '../../src/components/SettingsPanel.vue';
import { changedSettings, type SettingDescriptor } from '../../src/content/settings';

const settings = (editable = true, message?: string): SettingDescriptor[] => [
  { key: 'name', label: 'Group name', explanation: 'Moderators may rename the group.', control: 'text', value: 'AG Bone', editable },
  { key: 'description', label: 'Short description', explanation: 'One or two lines.', control: 'shortText', value: '', editable },
  {
    key: 'blind', label: 'Blind opinions', explanation: 'See others only after your own.', control: 'options', value: 'Optional', editable, message,
    options: [
      { value: 'Never', label: 'Never', explanation: 'Never: all visible.' },
      { value: 'Optional', label: 'Optional', explanation: 'Optional: the sender decides.' },
      { value: 'Default', label: 'Default', explanation: 'Default: on for new cases.' },
    ],
  },
];

const mounted: App[] = [];
function mount(list: SettingDescriptor[], onSave: (changes: Record<string, string>) => void = () => undefined, sections?: { key: string; label: string }[]) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: { common: { save: 'Save' }, shell: { settings: { saved: 'Saved.' } } } } });
  const app = createApp(SettingsPanel, { settings: list, sections, onSave });
  app.use(i18n).mount(root);
  mounted.push(app);
  return root;
}

afterEach(() => {
  for (const app of mounted.splice(0)) app.unmount();
  document.body.innerHTML = '';
});

describe('SettingsPanel', () => {
  it('SettingsPanel_Descriptors_RenderLabelExplanationAndTheSelectedOptionsExplanation', () => {
    const root = mount(settings());

    expect(root.textContent).toContain('Group name');
    expect(root.textContent).toContain('Moderators may rename the group.');
    expect(root.querySelectorAll('[data-setting]')).toHaveLength(3);
    expect(root.querySelectorAll('.seg button')).toHaveLength(3);
    expect(root.querySelector('[data-testid="option-explanation"]')?.textContent).toBe('Optional: the sender decides.');
  });

  it('SettingsPanel_ChoosingAnOption_ShowsItsExplanationAndSavesOnlyWhatChanged', async () => {
    const saved: Record<string, string>[] = [];
    const root = mount(settings(), (changes) => saved.push(changes));

    root.querySelector<HTMLButtonElement>('[data-value="Default"]')!.click();
    await nextTick();
    expect(root.querySelector('[data-testid="option-explanation"]')?.textContent).toBe('Default: on for new cases.');
    root.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit', { cancelable: true }));

    expect(saved).toEqual([{ blind: 'Default' }]);
  });

  it('SettingsPanel_NothingChanged_SaveIsDisabled', () => {
    expect(mount(settings()).querySelector<HTMLButtonElement>('[data-testid="settings-save"]')!.disabled).toBe(true);
  });

  it('SettingsPanel_ReadOnly_NoInputsNoSaveButNoLostValues', () => {
    const root = mount(settings(false));

    expect(root.querySelector<HTMLInputElement>('#set-name')!.readOnly).toBe(true);
    expect([...root.querySelectorAll<HTMLButtonElement>('.seg button')].every((b) => b.disabled)).toBe(true);
    expect(root.querySelector('[data-testid="settings-save"]')).toBeNull();
    expect(root.querySelector<HTMLInputElement>('#set-name')!.value).toBe('AG Bone');
  });

  it('SettingsPanel_RefusalMessage_IsShownInPlaceUnderTheSetting', () => {
    const root = mount(settings(true, 'Not possible: 12 cases in this group still have blind opinions on.'));

    const message = root.querySelector('[data-setting="blind"] [data-testid="setting-message"]');
    expect(message?.textContent).toBe('Not possible: 12 cases in this group still have blind opinions on.');
    expect(message?.getAttribute('role')).toBe('alert');
    expect(root.querySelector('[data-setting="name"] [data-testid="setting-message"]')).toBeNull();
  });
});

describe('changedSettings', () => {
  it('changedSettings_ReadOnlyOrUntouched_AreLeftOut', () => {
    const list = settings();
    list[1] = { ...list[1]!, editable: false };

    expect(changedSettings(list, { name: ' AG Bone ', description: 'x', blind: 'Never' })).toEqual({ blind: 'Never' });
  });
});

describe('SettingsPanel sections (REVIEW3, R15)', () => {
  const sectioned = (message?: string): SettingDescriptor[] => settings(true, message).map((s) => ({ ...s, section: s.key === 'blind' ? 'later' : 'basics' }));
  const sections = [{ key: 'basics', label: 'Basics' }, { key: 'later', label: 'Later' }];
  const mountSections = (list: SettingDescriptor[], onSave?: (changes: Record<string, string>) => void) => mount(list, onSave, sections);

  it('SettingsPanel_Sections_FirstPanelIsOpenTheOthersClosedAndEverySettingStaysInThePage', () => {
    const root = mountSections(sectioned());
    const panels = [...root.querySelectorAll<HTMLDetailsElement>('details.setfold')];

    expect(panels.map((p) => p.open)).toEqual([true, false]);
    expect(root.querySelectorAll('[data-setting]')).toHaveLength(3);
    expect(panels[1]!.querySelector('[data-setting="blind"]')).not.toBeNull();
  });

  it('SettingsPanel_Sections_APanelWithARefusalOpensItself', () => {
    const panels = [...mountSections(sectioned('Not possible.')).querySelectorAll<HTMLDetailsElement>('details.setfold')];

    expect(panels.map((p) => p.open)).toEqual([true, true]);
  });

  it('SettingsPanel_Sections_ChangeInAClosedPanelIsSavedWithTheRestByTheOneSave', async () => {
    const saved: Record<string, string>[] = [];
    const root = mountSections(sectioned(), (changes) => saved.push(changes));

    root.querySelector<HTMLButtonElement>('[data-setting="blind"] [data-value="Never"]')!.click();
    await nextTick();
    const input = root.querySelector<HTMLInputElement>('#set-name')!;
    input.value = 'AG Skin';
    input.dispatchEvent(new Event('input'));
    root.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit', { cancelable: true }));

    expect(saved).toEqual([{ name: 'AG Skin', blind: 'Never' }]);
    expect(root.querySelectorAll('details.setfold')[1]!.hasAttribute('open')).toBe(true);
  });
});
