/* eslint-disable vue/one-component-per-file -- small stubs of the page's neighbours */
// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

// ADMUSER1: the Account block of the admin user page: last sign-in text in the Status line, the quick "Add to communities" next to the
// Pending badge (which communities are offered, the add loop with a partial failure), and the action buttons in one row.
const getUser = vi.fn();
const listCommunities = vi.fn();
const saveUserCommunities = vi.fn();

vi.mock('vue-router', () => ({
  useRoute: () => ({ params: { id: 'u-1' } }),
  useRouter: () => ({ push: () => undefined }),
  RouterLink: defineComponent({ render() { return h('a', this.$slots.default?.()); } }),
}));
vi.mock('../../src/api/admin', () => ({
  getUser: (id: string) => getUser(id),
  listCommunities: () => listCommunities(),
  changeUserName: vi.fn(),
  changeUserEmail: vi.fn(),
  sendPasswordReset: vi.fn(),
  setUserRole: vi.fn(),
  userCommand: vi.fn(),
}));
vi.mock('../../src/api/memberships', () => ({ saveUserCommunities: (id: string, items: unknown[]) => saveUserCommunities(id, items) }));
vi.mock('../../src/api/account', () => ({ getPasswordRules: () => Promise.resolve({ ok: true, status: 200, data: [] }) }));
vi.mock('../../src/account/stepUp', () => ({ ensureTwoFactor: () => Promise.resolve(true) }));
const Stub = defineComponent({ render() { return h('div', this.$slots.default?.()); } });
vi.mock('../../src/components/AppShell.vue', () => ({ default: Stub }));
vi.mock('../../src/components/ProfilePanel.vue', () => ({ default: defineComponent({ render: () => h('i') }) }));
vi.mock('../../src/admin/MembershipGrid.vue', () => ({ default: defineComponent({ render: () => h('i') }) }));

const { default: AdminUserPage } = await import('../../src/pages/AdminUserPage.vue');
const { addAsMember, offeredCommunities } = await import('../../src/admin/quickCommunities');

const mounted: { app: App; root: HTMLElement }[] = [];
beforeEach(() => {
  getUser.mockReset();
  listCommunities.mockReset();
  saveUserCommunities.mockReset();
  listCommunities.mockResolvedValue({ ok: true, status: 200, data: [community('c-1', 'Alpha'), community('c-2', 'Beta'), community('c-3', 'Gamma')] });
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  document.body.innerHTML = '';
});

function community(id: string, name: string) {
  return { id, name, slug: id, acceptsRegistrations: false, memberCount: 0, groupCount: 0 };
}

function detail(over: { pending?: boolean; lastSignInOn?: string | null; memberships?: { communityId: string }[]; locked?: boolean } = {}) {
  return {
    user: {
      id: 'u-1', userName: 'anna', email: 'a@example.test', firstName: 'Anna', familyName: 'Muster', status: 'Active', lockedByAdmin: over.locked ?? false,
      emailConfirmed: true, roles: ['User'], pendingRegistration: over.pending ?? false,
    },
    banReason: null, lockoutEnd: null, accessFailedCount: 0, importedOn: null, takenOverOn: null, keepOnReimport: false,
    memberships: over.memberships ?? [], lastSignInOn: over.lastSignInOn ?? null,
  };
}

async function render(data: ReturnType<typeof detail>) {
  getUser.mockResolvedValue({ ok: true, status: 200, data });
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(AdminUserPage);
  app.component('RouterLink', Stub);
  app.use(createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } })).mount(root);
  mounted.push({ app, root });
  await vi.waitFor(() => expect(root.querySelector('[data-testid="user-status"]')).not.toBeNull());
  return root;
}

const q = (root: HTMLElement, id: string) => root.querySelector<HTMLElement>(`[data-testid="${id}"]`);

describe('last sign-in in the Status line', () => {
  it('render_WithASignInEntry_ShowsTheDateAndTimeInTheStatusRow', async () => {
    const root = await render(detail({ lastSignInOn: '2026-12-08T08:40:00Z' }));

    const text = q(root, 'user-last-sign-in')!;
    expect(text.closest('.statusrow')).not.toBeNull();
    expect(text.textContent).toMatch(/^Last sign-in: 8 Dec 2026, \d\d:\d\d$/);
  });

  it('render_WithoutAnEntry_SaysNotRecordedAndNeverNever', async () => {
    const root = await render(detail({ lastSignInOn: null }));

    expect(q(root, 'user-last-sign-in')!.textContent?.trim()).toBe('Last sign-in: not recorded');
  });
});

describe('the account actions row', () => {
  it('render_AllActions_AreInOneNoWrapRowWithSetPasswordLast', async () => {
    const root = await render(detail());

    const row = q(root, 'user-lock')!.closest('.acts')!;
    expect(row.classList.contains('acts1')).toBe(true);
    const ids = [...row.querySelectorAll('button')].map((b) => b.getAttribute('data-testid'));
    expect(ids).toEqual(['user-lock', 'user-ban', 'user-reset', 'set-password-open']);
  });
});

describe('quick add to communities', () => {
  it('render_PendingRegistration_ShowsTheControlNextToTheBadge', async () => {
    const root = await render(detail({ pending: true }));
    await vi.waitFor(() => expect(q(root, 'quick-add')).not.toBeNull());

    expect(q(root, 'quick-add')!.closest('.statusrow')).not.toBeNull();
    expect(root.querySelectorAll('[data-testid="quick-add-list"] input')).toHaveLength(3);
  });

  it('render_NotPending_ShowsNoControl', async () => {
    const root = await render(detail({ pending: false }));
    await nextTick();

    expect(q(root, 'user-pending-registration')).toBeNull();
    expect(q(root, 'quick-add')).toBeNull();
    expect(listCommunities).not.toHaveBeenCalled();
  });

  it('add_TwoPickedOneRefused_SavesEachAsMemberReportsBothAndReloads', async () => {
    saveUserCommunities.mockImplementation((_id: string, items: { communityId: string }[]) =>
      Promise.resolve(items[0]!.communityId === 'c-2' ? { ok: false, status: 409, code: 'Membership.Stale', errors: {} } : { ok: true, status: 204, data: undefined }));
    const root = await render(detail({ pending: true }));
    await vi.waitFor(() => expect(q(root, 'quick-add')).not.toBeNull());

    for (const id of ['c-1', 'c-2']) {
      const box = q(root, `quick-add-${id}`) as HTMLInputElement;
      box.checked = true;
      box.dispatchEvent(new Event('change'));
      await nextTick();
    }

    q(root, 'quick-add-confirm')!.click();
    await vi.waitFor(() => expect(q(root, 'admin-message')).not.toBeNull());

    expect(saveUserCommunities.mock.calls).toEqual([
      ['u-1', [{ communityId: 'c-1', role: 'Member', banReason: null, expectedRole: null }]],
      ['u-1', [{ communityId: 'c-2', role: 'Member', banReason: null, expectedRole: null }]],
    ]);
    const message = q(root, 'admin-message')!;
    expect(message.textContent).toContain('Added as member to: Alpha.');
    expect(message.textContent).toContain('Not added: Beta');
    expect(message.classList.contains('bad')).toBe(true);
    // The user is loaded again (a first membership was added), so the badge can go.
    expect(getUser).toHaveBeenCalledTimes(2);
  });
});

describe('the communities offered and the add loop', () => {
  it('offeredCommunities_UserAlreadyInOne_LeavesItOut', () => {
    const all = [community('c-1', 'Alpha'), community('c-2', 'Beta')];

    expect(offeredCommunities(all, [{ communityId: 'c-2' }]).map((c) => c.id)).toEqual(['c-1']);
  });

  it('addAsMember_EverythingRefused_AddedIsEmptyAndEachFailureIsNamed', async () => {
    saveUserCommunities.mockResolvedValue({ ok: false, status: 403, code: 'Forbidden', errors: {} });

    const result = await addAsMember('u-1', [{ id: 'c-1', name: 'Alpha' }, { id: 'c-2', name: 'Beta' }]);

    expect(result.added).toEqual([]);
    expect(result.failed.map((f) => f.name)).toEqual(['Alpha', 'Beta']);
  });
});
