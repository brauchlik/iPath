// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file -- the page under test, its grid and a blank route are three small components */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { computed, createApp, defineComponent, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, RouterView, useRoute, useRouter, type Router } from 'vue-router';
import AdminDetailTabs from '../../src/admin/AdminDetailTabs.vue';
import { useUnsavedGuard } from '../../src/admin/unsavedChanges';

// A detail page that keeps its tab in the address (as the user page does), with one grid holding pending changes on the groups tab.
const pendingChanges = ref(0);
// A panel that keeps its grid mounted while the tab is hidden (no gate on `active`).
let keepGrid = false;

const Grid = defineComponent({
  setup() {
    useUnsavedGuard(pendingChanges);
    return () => h('div', { 'data-testid': 'grid' });
  },
});

const Page = defineComponent({
  setup() {
    const route = useRoute();
    const router = useRouter();
    const active = computed(() => String(route.params.tab ?? 'account'));
    const tabs = [{ key: 'account', label: 'Account' }, { key: 'communities', label: 'Communities' }, { key: 'groups', label: 'Groups' }];
    return () => h(
      AdminDetailTabs,
      { tabs, testid: 'page', active: active.value, onChange: (key: string) => router.push(`/users/${String(route.params.id)}/${key}`) },
      { 'tab-groups': ({ active: shown }: { active: boolean }) => (shown || keepGrid ? h(Grid) : null) },
    );
  },
});

let app: App | undefined;
let router: Router;
let confirm: ReturnType<typeof vi.fn<(message?: string) => boolean>>;

async function open(path: string) {
  router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/users/:id/:tab?', component: Page }, { path: '/elsewhere', component: { render: () => null } }] });
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: { membership: { unsaved: '{n} unsaved change | {n} unsaved changes' } } } });
  app = createApp({ render: () => h(RouterView) });
  app.use(router).use(i18n);
  await router.push(path);
  app.mount(root);
  await router.isReady();
  await nextTick();
  return root;
}

const shownTab = (root: HTMLElement) => root.querySelector('[role="tab"][aria-selected="true"]')?.textContent?.trim();

beforeEach(() => {
  confirm = vi.fn<(message?: string) => boolean>();
  vi.stubGlobal('confirm', confirm);
  pendingChanges.value = 0;
  keepGrid = false;
});

afterEach(() => {
  app?.unmount();
  app = undefined;
  document.body.innerHTML = '';
  vi.unstubAllGlobals();
});

describe('unsaved changes on a detail page with the tab in the address', () => {
  it('Back_PendingChangesAndDismissed_StaysOnTheTabAndKeepsTheGrid', async () => {
    const root = await open('/users/u1/communities');
    await router.push('/users/u1/groups');
    await nextTick();
    pendingChanges.value = 1;
    await nextTick();
    confirm.mockReturnValue(false);

    router.back();
    await new Promise((resolve) => setTimeout(resolve, 20));
    await nextTick();

    expect(confirm).toHaveBeenCalledTimes(1);
    expect(router.currentRoute.value.path).toBe('/users/u1/groups');
    expect(shownTab(root)).toBe('Groups');
    expect(root.querySelector('[data-testid="grid"]')).not.toBeNull();
  });

  it('Forward_PendingChangesAndConfirmed_AsksOnceAndSwitches', async () => {
    const root = await open('/users/u1/groups');
    await router.push('/users/u1/communities');
    router.back();
    await new Promise((resolve) => setTimeout(resolve, 20));
    pendingChanges.value = 2;
    await nextTick();
    confirm.mockReturnValue(true);

    router.forward();
    await new Promise((resolve) => setTimeout(resolve, 20));
    await nextTick();

    expect(confirm).toHaveBeenCalledTimes(1);
    expect(router.currentRoute.value.path).toBe('/users/u1/communities');
    expect(shownTab(root)).toBe('Communities');
  });

  it('TabClick_PendingChangesAndConfirmed_AsksExactlyOnce', async () => {
    const root = await open('/users/u1/groups');
    pendingChanges.value = 1;
    await nextTick();
    confirm.mockReturnValue(true);

    root.querySelector<HTMLButtonElement>('[data-testid="tab-account"]')!.click();
    await new Promise((resolve) => setTimeout(resolve, 20));
    await nextTick();

    expect(confirm).toHaveBeenCalledTimes(1);
    expect(shownTab(root)).toBe('Account');
  });

  it('TabClick_PendingChangesAndDismissed_StaysWithoutAnnouncing', async () => {
    const root = await open('/users/u1/groups');
    pendingChanges.value = 1;
    await nextTick();
    confirm.mockReturnValue(false);

    root.querySelector<HTMLButtonElement>('[data-testid="tab-account"]')!.click();
    await new Promise((resolve) => setTimeout(resolve, 20));
    await nextTick();

    expect(router.currentRoute.value.path).toBe('/users/u1/groups');
    expect(shownTab(root)).toBe('Groups');
  });

  it('QueryChange_PendingChanges_DoesNotAsk', async () => {
    await open('/users/u1/groups');
    pendingChanges.value = 1;
    await nextTick();

    await router.replace({ query: { page: '2' } });

    expect(confirm).not.toHaveBeenCalled();
    expect(router.currentRoute.value.query.page).toBe('2');
  });

  it('OtherPerson_PendingChanges_Asks', async () => {
    await open('/users/u1/groups');
    pendingChanges.value = 1;
    await nextTick();
    confirm.mockReturnValue(false);

    await router.push('/users/u2/groups');

    expect(confirm).toHaveBeenCalledTimes(1);
    expect(router.currentRoute.value.params.id).toBe('u1');
  });

  // A grid that stays mounted on a hidden tab: a click must ask once (the router's guard), and the tab must follow the address.
  it('TabClick_GridStaysMounted_AsksOnceAndTheTabFollowsTheAddress', async () => {
    keepGrid = true;
    const root = await open('/users/u1/groups');
    pendingChanges.value = 1;
    await nextTick();
    confirm.mockReturnValueOnce(true).mockReturnValueOnce(false);

    root.querySelector<HTMLButtonElement>('[data-testid="tab-account"]')!.click();
    await new Promise((resolve) => setTimeout(resolve, 20));
    await nextTick();

    expect(confirm).toHaveBeenCalledTimes(1);
    expect(router.currentRoute.value.path).toBe('/users/u1/account');
    expect(shownTab(root)).toBe('Account');
  });
});
