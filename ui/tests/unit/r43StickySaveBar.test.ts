// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file -- a small host component per test */
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, reactive, type App, type Component } from 'vue';
import { createI18n } from 'vue-i18n';
import StickySaveBar from '../../src/components/StickySaveBar.vue';
import SettingsPanel from '../../src/components/SettingsPanel.vue';
import ProfilePanel from '../../src/components/ProfilePanel.vue';
import EmailSettingsTab from '../../src/admin/EmailSettingsTab.vue';
import SystemSettingsTab from '../../src/admin/SystemSettingsTab.vue';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import type { MailSettings } from '../../src/api/mail';
import type { SystemSettings } from '../../src/api/system';
import type { SettingDescriptor } from '../../src/content/settings';

// R43: the one sticky Save / Cancel bar, and that every converted form family shows it after an edit.
const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 6; i++) await nextTick();
  await new Promise((resolve) => setTimeout(resolve, 0));
  for (let i = 0; i < 6; i++) await nextTick();
};

async function mount(component: Component, props: Record<string, unknown>) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(component, props) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).mount(root);
  mounted.push({ app, root });
  await flush();
  return root;
}

afterEach(() => {
  mounted.splice(0).forEach(({ app, root }) => {
    app.unmount();
    root.remove();
  });
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

const bar = (root: HTMLElement) => root.querySelector<HTMLElement>('[data-testid="savebar"]');
const button = (root: HTMLElement, id: string) => root.querySelector<HTMLButtonElement>(`[data-testid="${id}"]`);
const edit = async (input: HTMLInputElement, value: string) => {
  input.value = value;
  input.dispatchEvent(new Event('input'));
  await flush();
};

function hosted(state: { dirty: boolean; message: string; failed: boolean; saving: boolean }, calls: string[]) {
  return mount(defineComponent({
    setup: () => () => h(StickySaveBar, {
      dirty: state.dirty, message: state.message, failed: state.failed, saving: state.saving,
      onSave: () => calls.push('save'), onCancel: () => calls.push('cancel'),
    }),
  }), {});
}

function hostedAlways(state: { dirty: boolean; message: string; failed: boolean }, calls: string[]) {
  return mount(defineComponent({
    setup: () => () => h(StickySaveBar, {
      always: true, dirty: state.dirty, message: state.message, failed: state.failed,
      onSave: () => calls.push('save'), onCancel: () => calls.push('cancel'),
    }),
  }), {});
}

describe('StickySaveBar', () => {
  it('bar_Always_ShowsWithoutChangesWithCancelAndSaveButNoUnsavedNote', async () => {
    const calls: string[] = [];
    const state = reactive({ dirty: false, message: '', failed: false });
    const root = await hostedAlways(state, calls);

    expect(bar(root)).not.toBeNull();
    expect(bar(root)?.querySelector('[data-testid="savebar-note"]')).toBeNull();
    expect(root.querySelector('[data-testid="savebar-live"]')?.textContent).toBe('');
    expect(button(root, 'savebar-save')!.disabled).toBe(false);
    button(root, 'savebar-save')!.click();
    button(root, 'savebar-cancel')!.click();
    expect(calls).toEqual(['save', 'cancel']);

    state.dirty = true;
    await flush();
    expect(bar(root)?.textContent).toContain('Unsaved changes');
    expect(root.querySelector('[data-testid="savebar-live"]')?.textContent).toBe('Unsaved changes');
  });

  it('bar_AlwaysWithFailure_ShowsTheMessageAsAnAlertInTheBar', async () => {
    const root = await hostedAlways(reactive({ dirty: false, message: 'Not saved.', failed: true }), []);

    expect(root.querySelector('[data-testid="savebar-message"]')?.getAttribute('role')).toBe('alert');
    expect(button(root, 'savebar-cancel')).not.toBeNull();
  });

  it('bar_Clean_IsNotShown', async () => {
    const root = await hosted(reactive({ dirty: false, message: '', failed: false, saving: false }), []);

    expect(bar(root)).toBeNull();
    expect(root.querySelector('[data-testid="savebar-save"]')).toBeNull();
  });

  it('bar_Dirty_ShowsALabelledRegionWithSaveAndCancelAndTheLiveRegionSaysUnsavedOnce', async () => {
    const state = reactive({ dirty: false, message: '', failed: false, saving: false });
    const root = await hosted(state, []);
    const live = root.querySelector('[data-testid="savebar-live"]')!;
    expect(live.textContent).toBe('');

    state.dirty = true;
    await flush();

    expect(bar(root)?.getAttribute('role')).toBe('region');
    expect(bar(root)?.getAttribute('aria-label')).toBe('Save changes');
    expect(bar(root)?.textContent).toContain('Unsaved changes');
    expect(live.textContent).toBe('Unsaved changes');
    expect(live.getAttribute('aria-live')).toBe('polite');
    expect(root.querySelectorAll('[data-testid="savebar-save"]')).toHaveLength(1);
    expect(root.contains(document.activeElement) && document.activeElement !== document.body).toBe(false);
  });

  it('bar_SaveAndCancel_Emit', async () => {
    const calls: string[] = [];
    const root = await hosted(reactive({ dirty: true, message: '', failed: false, saving: false }), calls);

    button(root, 'savebar-save')!.click();
    button(root, 'savebar-cancel')!.click();

    expect(calls).toEqual(['save', 'cancel']);
  });

  it('bar_AfterSaveOrCancel_HidesAgain', async () => {
    const state = reactive({ dirty: true, message: '', failed: false, saving: false });
    const root = await hosted(state, []);
    expect(bar(root)).not.toBeNull();

    state.dirty = false;
    await flush();
    expect(bar(root)).toBeNull();

    state.dirty = true;
    await flush();
    expect(bar(root)).not.toBeNull();
    state.dirty = false;
    await flush();
    expect(bar(root)).toBeNull();
  });

  it('bar_Saving_DisablesBothButtons', async () => {
    const root = await hosted(reactive({ dirty: true, message: '', failed: false, saving: true }), []);

    expect(button(root, 'savebar-save')!.disabled).toBe(true);
    expect(button(root, 'savebar-cancel')!.disabled).toBe(true);
  });

  it('bar_Failure_ShowsItsMessageAsAnAlertWhileDirty', async () => {
    const state = reactive({ dirty: true, message: 'Not saved: someone else changed it.', failed: true, saving: false });
    const root = await hosted(state, []);

    const message = root.querySelector('[data-testid="savebar-message"]')!;
    expect(message.textContent).toBe('Not saved: someone else changed it.');
    expect(message.getAttribute('role')).toBe('alert');
  });

  it('bar_ConfirmationAfterSave_ShowsWithoutButtonsThenGoes', async () => {
    const state = reactive({ dirty: true, message: '', failed: false, saving: false });
    const root = await hosted(state, []);
    vi.useFakeTimers();

    state.dirty = false;
    state.message = 'Saved.';
    await vi.advanceTimersByTimeAsync(0);
    await nextTick();

    expect(root.querySelector('[data-testid="savebar-message"]')?.textContent).toBe('Saved.');
    expect(root.querySelector('[data-testid="savebar-save"]')).toBeNull();

    await vi.advanceTimersByTimeAsync(4500);
    expect(bar(root)).toBeNull();
  });

  it('bar_ConfirmationWhileDirtyAgain_IsNotShown', async () => {
    const state = reactive({ dirty: false, message: 'Saved.', failed: false, saving: false });
    const root = await hosted(state, []);

    state.dirty = true;
    await flush();

    expect(root.querySelector('[data-testid="savebar-message"]')).toBeNull();
  });
});

describe('forms with the bar', () => {
  const settings: SettingDescriptor[] = [{ key: 'name', label: 'Group name', explanation: 'Name.', control: 'text', value: 'AG Bone', editable: true }];

  it('settingsPanel_StickyAfterAnEdit_ShowsTheBarAndSaveSendsTheChange', async () => {
    const saved: Record<string, string>[] = [];
    const root = await mount(SettingsPanel, { settings, sticky: true, onSave: (changes: Record<string, string>) => saved.push(changes) });
    expect(bar(root)).toBeNull();
    expect(root.querySelector('.pfoot')).toBeNull();

    await edit(root.querySelector<HTMLInputElement>('#set-name')!, 'AG Bone 2');
    expect(bar(root)).not.toBeNull();
    button(root, 'settings-save')!.click();

    expect(saved).toEqual([{ name: 'AG Bone 2' }]);
  });

  it('settingsPanel_StickyFieldRefusalOffScreen_AlsoShowsInTheBar', async () => {
    const refused = [{ ...settings[0]!, message: 'That name is taken.' }];
    const root = await mount(SettingsPanel, { settings: refused, sticky: true });
    await edit(root.querySelector<HTMLInputElement>('#set-name')!, 'AG Bone 2');

    expect(root.querySelector('[data-testid="settings-bar-message"]')?.textContent).toBe('That name is taken.');
  });

  it('settingsPanel_NotSticky_KeepsTheFooterOfADialog', async () => {
    const root = await mount(SettingsPanel, { settings });

    expect(root.querySelector('.pfoot')).not.toBeNull();
    expect(bar(root)).toBeNull();
  });

  const system: SystemSettings = {
    defaultCommunityId: null, contactAddress: null, draftRetentionDays: 30, eventLogRetentionDays: 365, readOnly: false, readOnlyMessage: null,
    activeLanguages: null, adminSetsImportedPasswords: false, version: 'v1',
  };

  it('systemSettingsTab_AfterAnEdit_ShowsTheBar', async () => {
    vi.stubGlobal('fetch', () => Promise.resolve(new Response('[]', { status: 200, headers: { 'Content-Type': 'application/json' } })));
    const root = await mount(SystemSettingsTab, { settings: system });
    expect(bar(root)).toBeNull();

    await edit(root.querySelector<HTMLInputElement>('[data-testid="system-draft-days"]')!, '45');

    expect(bar(root)).not.toBeNull();
    expect(button(root, 'system-save')).not.toBeNull();
    expect(button(root, 'system-cancel')).not.toBeNull();
  });

  const mail: MailSettings = {
    host: null, port: null, security: null, userName: null, fromAddress: null, fromName: null, replyTo: null, passwordSet: false, passwordSetOn: null,
    passwordUnreadable: false, source: 'None', effective: { source: 'None', host: null, port: null, security: null, userName: null, fromAddress: null, fromName: null, replyTo: null, passwordSet: false }, serverConfiguration: null, sendingPaused: false, sendingPausedOn: null, sendingPausedBy: null, version: 'v1',
  } as MailSettings;

  it('emailSettingsTab_AfterAnEdit_ShowsTheBarAndCancelHidesIt', async () => {
    const root = await mount(EmailSettingsTab, { settings: mail });
    expect(bar(root)).toBeNull();

    await edit(root.querySelector<HTMLInputElement>('[data-testid="mail-from-name"]')!, 'iPath');
    expect(bar(root)).not.toBeNull();
    button(root, 'mail-settings-cancel')!.click();
    await flush();

    expect(bar(root)).toBeNull();
  });

  it('profilePanel_AfterAnEdit_ShowsTheBar', async () => {
    const profile = {
      firstName: 'Ada', familyName: 'Lovelace', initials: null, specialisation: null, organisation: null, phone: null, street: null, postalCode: null,
      city: null, country: null, title: null, isConsultant: false, allowInAppMessages: true, version: 'v1',
    };
    vi.stubGlobal('fetch', () => Promise.resolve(new Response(JSON.stringify(profile), { status: 200, headers: { 'Content-Type': 'application/json' } })));
    const root = await mount(ProfilePanel, { userId: 'u1' });
    expect(bar(root)).toBeNull();

    await edit(root.querySelector<HTMLInputElement>('[data-testid="profile-phone"]')!, '+41 61 000 00 00');

    expect(bar(root)).not.toBeNull();
    expect(button(root, 'profile-save')).not.toBeNull();
  });
});
