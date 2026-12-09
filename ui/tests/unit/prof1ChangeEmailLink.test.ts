// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter } from 'vue-router';
import en from '../../src/locales/en.json';
import de from '../../src/locales/de.json';
import fr from '../../src/locales/fr.json';
import { unflatten } from '../../src/i18n/locale';

// PROF1: the "Change" link next to the email address on My profile goes to the email form on the Security page, and that page scrolls to and focuses the form.
const me = ref<{ account: { id: string; userName: string; email: string; roles: string[]; hasPassword: boolean } } | null>(null);
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me }) }));
const stub = (testid: string) => ({ render: () => h('div', { 'data-testid': testid }) });
vi.mock('../../src/components/AppShell.vue', () => ({ default: { render(this: { $slots: { default?: () => unknown[] } }) { return h('div', this.$slots.default?.() as never); } } }));
vi.mock('../../src/components/NotificationFilterBlock.vue', () => ({ default: stub('stub-notifications') }));
vi.mock('../../src/components/ProfilePanel.vue', () => ({ default: stub('stub-profile-panel') }));
vi.mock('../../src/components/ChangePasswordBlock.vue', () => ({ default: stub('stub-change-password') }));
vi.mock('../../src/components/OwnApiTokensBlock.vue', () => ({ default: stub('stub-tokens') }));
vi.mock('../../src/components/TwoFactorBlock.vue', () => ({ default: stub('stub-two-factor') }));

const { default: MyProfilePage } = await import('../../src/pages/MyProfilePage.vue');
const { default: SecurityPage } = await import('../../src/pages/SecurityPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

async function render(page: object, path: string, locale: 'en' | 'de' | 'fr' = 'en') {
  me.value = { account: { id: 'u1', userName: 'anna', email: 'anna@example.org', roles: [], hasPassword: true } };
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/account/profile', component: page },
      { path: '/account/security', component: page },
    ],
  });
  await router.push(path);
  await router.isReady();
  const root = document.createElement('div');
  document.body.append(root);
  const messages = { en: unflatten(en), de: unflatten(de), fr: unflatten(fr) };
  const app = createApp({ render: () => h(page) });
  app.use(router).use(createI18n({ legacy: false, locale, messages })).mount(root);
  mounted.push({ app, root });
  await nextTick();
  return root;
}

describe('My profile: change email link', () => {
  it('render_SignedIn_ShowsLabelledValuesAndALinkToTheEmailForm', async () => {
    const root = await render(MyProfilePage, '/account/profile');
    expect(root.querySelector('[data-testid="profile-ids"]')?.textContent).toContain('User name: anna');
    expect(root.querySelector('[data-testid="profile-ids"]')?.textContent).toContain('Email: anna@example.org');
    const link = root.querySelector('[data-testid="profile-email-change"]') as HTMLAnchorElement;
    expect(link.textContent).toBe('Change');
    expect(link.getAttribute('href')).toBe('/account/security#change-email');
  });

  it('render_German_LabelsAndLinkAreTranslated', async () => {
    const root = await render(MyProfilePage, '/account/profile', 'de');
    expect(root.querySelector('[data-testid="profile-ids"]')?.textContent).toContain('Benutzername: anna');
    expect(root.querySelector('[data-testid="profile-email-change"]')?.textContent).toBe('Ändern');
  });

  it.each([['en', en], ['de', de], ['fr', fr]] as const)('securityHint_%s_MentionsTheEmailAddress', (_l, messages) => {
    expect((messages as Record<string, string>)['profile.securityHint']).toMatch(/e-?mail/i);
  });
});

describe('Security page: anchor', () => {
  it('render_WithTheHash_FocusesTheEmailField', async () => {
    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    const page = { render: () => h('div', [h(SecurityPage)]) };
    const root = await render(page, '/account/security#change-email');
    await nextTick();
    expect(root.querySelector('#change-email')).not.toBeNull();
    expect(scroll).toHaveBeenCalled();
    expect(document.activeElement?.id).toBe('ce-email');
  });

  it('render_WithoutTheHash_DoesNotMoveFocus', async () => {
    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    const page = { render: () => h('div', [h(SecurityPage)]) };
    await render(page, '/account/security');
    expect(scroll).not.toHaveBeenCalled();
  });
});
