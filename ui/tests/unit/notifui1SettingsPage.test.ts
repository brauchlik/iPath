// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App, type Slots } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter } from 'vue-router';
import en from '../../src/locales/en.json';
import de from '../../src/locales/de.json';
import fr from '../../src/locales/fr.json';
import { unflatten } from '../../src/i18n/locale';

// NOTIFUI1: the general notification settings are the section "For all my groups" on the notification settings page; the profile page only links there;
// the group dialog's "follows your default" lines link to the section.
const me = ref({ account: { id: 'u1', userName: 'anna', email: 'anna@example.org', roles: [], hasPassword: true } });
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me }) }));
vi.mock('../../src/components/AppShell.vue', () => ({ default: { render(this: { $slots: { default?: () => unknown[] } }) { return h('div', this.$slots.default?.() as never); } } }));
vi.mock('../../src/components/ProfilePanel.vue', () => ({ default: { render: () => h('div', { 'data-testid': 'stub-profile-panel' }) } }));
vi.mock('../../src/questionnaires/BodySiteChips.vue', () => ({ default: { render: () => h('div') } }));
vi.mock('../../src/components/CaseTypeChecks.vue', () => ({ default: { render: () => h('div') } }));
vi.mock('../../src/content/valueSets', () => ({ defaultValueSet: { topography: 't' }, ensureTitles: async () => undefined, labelOf: (_v: string, _l: string, code: string) => code }));
vi.mock('../../src/components/ModalDialog.vue', () => ({
  default: (_props: unknown, { slots }: { slots: Slots }) => h('div', [slots.default?.(), slots.footer?.({ close: () => undefined })]),
}));

const settings = { bodySiteCodes: [], profileVersion: 'v1', emailTaskAlerts: false, caseTypes: [], mailLanguage: null, emailNewCases: false, emailUnreadMessages: false, emailIncludesCaseContent: true };
const item = {
  groupId: 'g1', groupName: 'Group', communityName: 'Community',
  sources: { newCase: true, commentOnAnyCase: false, commentOnMyCase: true, newCaseMail: false, newCaseContent: true, commentOnAnyCaseMail: false, commentOnMyCaseMail: false },
  useProfileFilter: true, filterCodes: [], effectiveFilterCodes: [], dailySummary: false, isDefault: false,
  caseTypes: [], effectiveCaseTypes: [], groupCaseTypes: [], mailUsesProfile: true, contentUsesProfile: true, communityAllowsContent: true,
};
const putSettings = vi.fn().mockResolvedValue({ ok: true, data: { ...settings, emailUnreadMessages: true, profileVersion: 'v2' } });
vi.mock('../../src/api/notifications', () => ({
  getNotificationSettings: async () => ({ ok: true, data: settings }),
  putNotificationSettings: (...args: unknown[]) => putSettings(...args),
  getGroupSubscriptions: async () => ({ ok: true, data: [item] }),
  putGroupSubscription: async () => ({ ok: true, data: item }),
  deleteGroupSubscription: async () => ({ ok: true }),
}));

const { default: MyProfilePage } = await import('../../src/pages/MyProfilePage.vue');
const { default: MyNotificationSettingsPage } = await import('../../src/pages/MyNotificationSettingsPage.vue');
const { default: SubscriptionDialog } = await import('../../src/components/SubscriptionDialog.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  putSettings.mockClear();
});

async function render(page: object, path: string, props: Record<string, unknown> = {}, locale: 'en' | 'de' | 'fr' = 'en') {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/:p(.*)*', component: page }] });
  await router.push(path);
  await router.isReady();
  const root = document.createElement('div');
  document.body.append(root);
  const messages = { en: unflatten(en), de: unflatten(de), fr: unflatten(fr) };
  const app = createApp({ render: () => h(page, props) });
  app.use(router).use(createI18n({ legacy: false, locale, messages })).mount(root);
  mounted.push({ app, root });
  for (let i = 0; i < 8; i++) await nextTick();
  return { root, router };
}

const q = (root: HTMLElement, id: string) => root.querySelector<HTMLElement>(`[data-testid="${id}"]`);

describe('NOTIFUI1 profile page', () => {
  it('shows the link to the notification settings and no longer the settings block', async () => {
    const { root } = await render(MyProfilePage, '/my/profile');

    const link = q(root, 'notif-settings-link') as HTMLAnchorElement;
    expect(link.getAttribute('href')).toBe('/my/notification-settings');
    expect(link.textContent).toBe('My notification settings');
    expect(root.textContent).toContain('Bell and e-mail notifications, for all groups and per group.');
    expect(q(root, 'notification-filter')).toBeNull();
    expect(q(root, 'notif-email-unread')).toBeNull();
  });
});

describe('NOTIFUI1 notification settings page', () => {
  it('shows the section "For all my groups" and the per-group table in their own tabs', async () => {
    const { root } = await render(MyNotificationSettingsPage, '/my/notification-settings');

    const section = root.querySelector('#notif-defaults');
    const table = q(root, 'notif-settings-table');
    expect(section?.querySelector('h2')?.textContent).toBe('For all my groups');
    expect(section?.textContent).toContain('These apply to every group unless a group has its own choice.');
    for (const id of ['notif-email-new-cases', 'notif-email-unread', 'notif-email-tasks', 'notif-email-content', 'notif-save']) expect(q(root, id)).not.toBeNull();
    expect(table?.querySelectorAll('tbody tr').length).toBe(1);
    expect(section!.compareDocumentPosition(table!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('NOTIFUI2: shows the first tab by default, the second for #notif-groups, the other panel hidden', async () => {
    const shown = (root: HTMLElement, id: string) => q(root, id)!.style.display !== 'none';
    const first = await render(MyNotificationSettingsPage, '/my/notification-settings');
    expect(q(first.root, 'notif-tab-defaults')?.textContent?.trim()).toBe('For all my groups');
    expect(q(first.root, 'notif-tab-groups')?.textContent?.trim()).toBe('Per group');
    expect(q(first.root, 'notif-tab-defaults')?.getAttribute('aria-selected')).toBe('true');
    expect(shown(first.root, 'notif-panel-defaults')).toBe(true);
    expect(shown(first.root, 'notif-panel-groups')).toBe(false);

    const second = await render(MyNotificationSettingsPage, '/my/notification-settings#notif-groups');
    expect(q(second.root, 'notif-tab-groups')?.getAttribute('aria-selected')).toBe('true');
    expect(shown(second.root, 'notif-panel-defaults')).toBe(false);
    expect(shown(second.root, 'notif-panel-groups')).toBe(true);
    expect(q(second.root, 'notif-panel-groups')?.contains(q(second.root, 'notif-settings-table'))).toBe(true);
    expect(q(second.root, 'notif-panel-groups')?.textContent).not.toContain('For each group');
  });

  it('NOTIFUI2: a click on a tab replaces the hash, the arrow keys move between the tabs', async () => {
    const { root, router } = await render(MyNotificationSettingsPage, '/my/notification-settings');

    q(root, 'notif-tab-groups')!.click();
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(router.currentRoute.value.hash).toBe('#notif-groups');
    expect(q(root, 'notif-panel-groups')!.style.display).not.toBe('none');
    expect(q(root, 'notif-panel-defaults')!.style.display).toBe('none');

    q(root, 'notif-tab-groups')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true }));
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(router.currentRoute.value.hash).toBe('#notif-defaults');
    expect(q(root, 'notif-tab-defaults')?.getAttribute('aria-selected')).toBe('true');
    router.back();
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(router.currentRoute.value.hash).toBe('#notif-defaults'); // replace: the two switches left no history entries, Back has nowhere to go
  });

  it('saves the section like before: all values in one call, with the new unread label', async () => {
    const { root } = await render(MyNotificationSettingsPage, '/my/notification-settings');
    expect(q(root, 'notif-save')?.hasAttribute('disabled')).toBe(true);

    q(root, 'notif-email-unread')!.click();
    await nextTick();
    q(root, 'notif-save')!.click();
    for (let i = 0; i < 4; i++) await nextTick();

    expect(putSettings).toHaveBeenCalledWith([], false, [], false, true, true);
    expect(q(root, 'notif-message')?.textContent).toBe('Profile saved.');
    expect(root.textContent).toContain('E-mail me once a day when I have unread personal messages');
  });

  it('scrolls to the section for the #notif-defaults link', async () => {
    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    await render(MyNotificationSettingsPage, '/my/notification-settings#notif-defaults');
    expect(scroll).toHaveBeenCalled();
  });
});

describe('NOTIFUI1 group dialog', () => {
  it('links "your default for all groups" to the section and closes', async () => {
    const onClose = vi.fn();
    const { root, router } = await render(SubscriptionDialog, '/my/notification-settings', { groupId: 'g1', groupName: 'Group', onClose });

    expect(q(root, 'sub-mail-hint')?.textContent).toContain('E-mail for new cases follows your default for all groups: off.');
    expect(q(root, 'sub-mail-hint')?.textContent).not.toContain('profile');
    expect(q(root, 'sub-content-hint')?.textContent).toContain('follow your default for all groups: on.');
    const links = root.querySelectorAll<HTMLAnchorElement>('[data-testid="notif-defaults-link"]');
    expect(links.length).toBe(2);
    expect(links[0]!.getAttribute('href')).toBe('/my/notification-settings#notif-defaults');

    links[0]!.click();
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(onClose).toHaveBeenCalled();
    expect(router.currentRoute.value.hash).toBe('#notif-defaults');
  });
});

describe('NOTIFUI2 dialog link on the second tab', () => {
  it('switches the page to the first tab', async () => {
    const page = await render(MyNotificationSettingsPage, '/my/notification-settings#notif-groups');
    q(page.root, 'notif-settings-table')!.querySelector<HTMLElement>('tbody tr')!.click();
    await nextTick();
    for (let i = 0; i < 8; i++) await nextTick();
    expect(q(page.root, 'notif-panel-defaults')!.style.display).toBe('none');

    q(page.root, 'sub-mail-hint')!.querySelector<HTMLAnchorElement>('[data-testid="notif-defaults-link"]')!.click();
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(page.router.currentRoute.value.hash).toBe('#notif-defaults');
    expect(q(page.root, 'notif-panel-defaults')!.style.display).not.toBe('none');
    expect(q(page.root, 'notif-panel-groups')!.style.display).toBe('none');
  });
});

describe('NOTIFUI1 locale keys', () => {
  const keys = ['notif.defaults.title', 'notif.defaults.intro', 'notif.defaults.linkText', 'notif.profileLink.text', 'notif.tab.defaults', 'notif.tab.groups', 'notif.emailUnread', 'notif.emailUnreadHint'];
  it.each([['en', en], ['de', de], ['fr', fr]] as const)('%s has the new keys', (_l, messages) => {
    for (const key of keys) expect((messages as Record<string, string>)[key], key).toBeTruthy();
  });

  it.each([['en', en, /personal messages/], ['de', de, /persönliche[rn]? Nachrichten/], ['fr', fr, /messages personnels/]] as const)('%s unread label says personal messages', (_l, messages, word) => {
    const m = messages as Record<string, string>;
    expect(m['notif.emailUnread']).toMatch(word);
    expect(m['notif.emailUnreadHint']).toMatch(word);
  });

  it.each([['en', en], ['de', de], ['fr', fr]] as const)('%s dialog "follows" lines point to the defaults, not the profile', (_l, messages) => {
    const m = messages as Record<string, string>;
    for (const key of ['notif.mail.followsOn', 'notif.mail.followsOff', 'notif.content.followsOn', 'notif.content.followsOff']) {
      expect(m[key]).toContain('{link}');
      expect(m[key]).not.toMatch(/profil/i);
    }
  });
});
