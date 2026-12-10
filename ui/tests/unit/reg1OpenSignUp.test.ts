// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file */
// REG1: what the open sign-up changes in the UI: the "Create an account" link without a community, the pending filter and badge of
// Admin > Users, the start page text of an account that waits for an administrator.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import type { AdminUser } from '../../src/api/admin';
import type { Me as MyAccount, RegistrationPage } from '../../src/api/types';

const flushPromises = () => new Promise((resolve) => setTimeout(resolve, 0));
const registration = ref<RegistrationPage | null>(null);
const me = ref<MyAccount | null>(null);
const listProps = ref<Record<string, unknown>>({});

vi.mock('../../src/account/useRegistration', () => ({ useRegistration: () => ({ page: registration }) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me }) }));
vi.mock('../../src/components/LanguageSwitcher.vue', () => ({ default: defineComponent({ render: () => h('span') }) }));
vi.mock('../../src/components/AppShell.vue', () => ({ default: defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) }) }));
vi.mock('../../src/components/FrontPageBlock.vue', () => ({ default: defineComponent({ render: () => h('span') }) }));
vi.mock('../../src/components/NewsList.vue', () => ({ default: defineComponent({ render: () => h('span') }) }));
vi.mock('../../src/api/admin', () => ({ listCommunities: async () => ({ ok: true, data: [] }), searchUsers: vi.fn(), getUserCounts: vi.fn() }));
// The list page is replaced by a plain one that keeps what the page gave it, and renders the status cell of one row.
vi.mock('../../src/admin/AdminListPage.vue', () => ({
  default: defineComponent({
    inheritAttrs: false,
    setup: (_, { attrs, slots }) => () => {
      listProps.value = attrs;
      return h('div', [slots['cell-status']?.({ row: sampleUser }), slots['cell-created']?.({ row: sampleUser })]);
    },
  }),
}));

const { default: PublicHeader } = await import('../../src/components/PublicHeader.vue');
const { default: SignedInHome } = await import('../../src/components/SignedInHome.vue');
const { default: AdminUsersPage } = await import('../../src/pages/AdminUsersPage.vue');

const sampleUser: AdminUser = {
  id: 'u1', userName: 'new.person', email: 'new.person@example.org', firstName: 'New', familyName: 'Person', status: 'Active',
  emailConfirmed: true, lockedByAdmin: false, imported: false, roles: ['User'], organisation: null, groups: 0, pendingRegistration: true, createdOn: '2026-12-06T09:00:00Z',
};

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  registration.value = null;
  me.value = null;
  listProps.value = {};
});

async function mount(component: object) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en } as never, missingWarn: false, fallbackWarn: false });
  const app = createApp(component);
  app.component('RouterLink', defineComponent({ props: { to: { type: String, default: '' } }, setup: (props, { slots }) => () => h('a', { href: String(props.to) }, slots.default?.()) }));
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await flushPromises();
  return root;
}

const pageOf = (open: boolean): RegistrationPage => ({ open, id: null, slug: null, name: null, generalTerms: null, communityTerms: null });

const account = (overrides: Partial<MyAccount>): MyAccount => ({
  account: { id: 'a1', userName: 'x', email: 'x@example.org', roles: ['User'], hasPassword: true, externalLogins: [], termsRequired: false },
  profile: { firstName: 'Ada', familyName: 'Example', initials: 'AE', completeness: { complete: true, missing: [] } },
  memberships: [],
  pendingApplications: [],
  ...overrides,
} as MyAccount);

describe('PublicHeader', () => {
  // The header offers "Sign in" (the sign-in page offers "Create an account" when sign-up is open), whatever the registration state.
  it('signIn_LinkShownWhetherSignUpIsOpenOrClosed', async () => {
    for (const open of [true, false]) {
      registration.value = pageOf(open);
      const link = (await mount(PublicHeader)).querySelector('.reg-link');
      expect(link?.textContent?.trim()).toBe('Sign in');
      expect(link?.getAttribute('href')).toBe('/login');
    }
  });
});

describe('SignedInHome', () => {
  it('start_NoCommunityAndNoApplication_SaysAnAdministratorMustAddYou', async () => {
    me.value = account({});
    const root = await mount(SignedInHome);
    expect(root.querySelector('[data-testid="waiting-for-administrator"]')?.textContent).toContain('Your account is waiting for an administrator to add you to a community.');
  });

  it('start_PendingApplication_KeepsItsOwnTextOnly', async () => {
    me.value = account({ pendingApplications: [{ communityId: 'c1', name: 'Demo', slug: 'demo', appliedOn: '2026-12-01T00:00:00Z' }] });
    const root = await mount(SignedInHome);
    expect(root.querySelector('[data-testid="waiting-for-administrator"]')).toBeNull();
    expect(root.querySelector('[data-testid="pending"]')).not.toBeNull();
  });

  it('start_SystemAdminWithoutCommunity_NoWaitingText', async () => {
    me.value = account({ account: { id: 'a1', userName: 'x', email: 'x@example.org', roles: ['User', 'Admin'], hasPassword: true, externalLogins: [], termsRequired: false } } as Partial<MyAccount>);
    expect((await mount(SignedInHome)).querySelector('[data-testid="waiting-for-administrator"]')).toBeNull();
  });

  it('start_Member_NoWaitingText', async () => {
    me.value = account({ memberships: [{ communityId: 'c1', name: 'Demo', slug: 'demo', role: 'Member' }] });
    expect((await mount(SignedInHome)).querySelector('[data-testid="waiting-for-administrator"]')).toBeNull();
  });
});

describe('AdminUsersPage', () => {
  it('list_OffersThePendingFilterTheBadgeAndTheCreatedSort', async () => {
    const root = await mount(AdminUsersPage);

    const chips = listProps.value.chips as { key: string; label: string }[];
    const columns = listProps.value.columns as { key: string; sortable?: boolean }[];
    expect(chips.map((c) => c.key)).toContain('pending');
    expect(chips.find((c) => c.key === 'pending')?.label).toBe('Without community');
    expect(columns.find((c) => c.key === 'created')?.sortable).toBe(true);
    expect(root.querySelector('[data-testid="pending-registration"]')?.textContent).toBe('Pending registration');
    expect(root.textContent).toContain('2026');
  });
});
