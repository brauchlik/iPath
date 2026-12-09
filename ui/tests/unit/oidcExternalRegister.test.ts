// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file */
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, type App } from 'vue';
import { RouterView, createMemoryHistory, createRouter, type Router } from 'vue-router';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

const complete = vi.fn();
const pending = vi.fn();
const registrationPage = vi.fn();
vi.mock('../../src/api/account', () => ({
  completeExternalRegistration: (provider: string, body: unknown) => complete(provider, body),
  getPendingExternalSignIn: (provider: string) => pending(provider),
  getRegistration: () => registrationPage(),
}));
const refresh = vi.fn();
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: { value: null }, refresh: () => refresh() }) }));
vi.mock('../../src/components/PublicLayout.vue', () => ({ default: defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) }) }));

const { useRegistration } = await import('../../src/account/useRegistration');
const { default: ExternalRegisterPage } = await import('../../src/pages/ExternalRegisterPage.vue');

const openWithoutCommunity = { open: true, id: null, slug: null, name: null, generalTerms: { version: 2, text: 'General' }, communityTerms: null };
const withCommunity = {
  open: true, id: 'c1', slug: 'front', name: 'Front Community', generalTerms: { version: 2, text: 'General' }, communityTerms: { version: 5, text: 'Rules' },
};

const mounted: { app: App; root: HTMLElement }[] = [];
let router: Router;
beforeEach(() => {
  complete.mockReset();
  pending.mockReset();
  pending.mockResolvedValue({
    ok: true, status: 200, data: { email: 'person@example.org', givenName: 'Grace', familyName: 'Hopper', providerDisplayName: 'Google' },
  });
  // GOOG3: by default no default community takes the application (the switch alone is on, or nothing applies).
  registrationPage.mockReset();
  registrationPage.mockResolvedValue({ ok: true, status: 200, data: openWithoutCommunity });
  refresh.mockReset();
  refresh.mockResolvedValue(undefined);
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

async function render(path: string) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } });
  router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: defineComponent({ render: () => h('div', 'home') }) },
      { path: '/account/register/:provider(google|oidc)', component: ExternalRegisterPage },
      { path: '/welcome', component: defineComponent({ render: () => h('div', 'welcome') }) },
    ],
  });
  const app = createApp(defineComponent({ render: () => h(RouterView) }));
  app.component('RouterLink', defineComponent({ props: { to: { type: String, default: '' } }, setup: (props, { slots }) => () => h('a', { href: String(props.to) }, slots.default?.()) }));
  app.use(i18n).use(router);
  await router.push(path);
  await router.isReady();
  app.mount(root);
  mounted.push({ app, root });
  await nextTick();
  await nextTick();
  return root;
}

// The registration answer is shared by the whole app (one copy): take the current mock's answer and let the page redraw.
async function reloadRegistration() {
  await useRegistration().reload();
  await nextTick();
  await nextTick();
}

async function submit(root: HTMLElement, userName: string, firstName = '') {
  if (userName) {
    const input = root.querySelector<HTMLInputElement>('#ext-user-name')!;
    input.value = userName;
    input.dispatchEvent(new Event('input'));
  }
  if (firstName) {
    const input = root.querySelector<HTMLInputElement>('#ext-first-name')!;
    input.value = firstName;
    input.dispatchEvent(new Event('input'));
  }
  await nextTick();
  root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
  await nextTick();
  await nextTick();
}

describe('ExternalRegisterPage', () => {
  it('load_PendingSignIn_ShowsTheVerifiedEmailAndPrefillsTheNames', async () => {
    const root = await render('/account/register/google');

    expect(pending).toHaveBeenCalledWith('google');
    const email = root.querySelector<HTMLInputElement>('#ext-email')!;
    expect(email.value).toBe('person@example.org');
    expect(email.readOnly).toBe(true);
    expect(root.textContent).toContain('Verified by Google');
    expect(root.textContent).toContain('You signed in with Google. Choose a user name to finish creating your account.');
    expect(root.querySelector<HTMLInputElement>('#ext-first-name')!.value).toBe('Grace');
    expect(root.querySelector<HTMLInputElement>('#ext-family-name')!.value).toBe('Hopper');
    expect(root.querySelector<HTMLInputElement>('#ext-user-name')!.value).toBe('');
  });

  it('load_NoPendingSignIn_ShowsTheNoticeAndNoEmail', async () => {
    pending.mockResolvedValue({ ok: false, status: 401, code: 'Account.ExternalLoginMissing', errors: {} });

    const root = await render('/account/register/google');

    expect(root.querySelector('#ext-email')).toBeNull();
    expect(root.textContent).toContain(en['error.Account.ExternalLoginMissing']);
  });

  it('submit_ClosedSignUp_ShowsTheRegistrationClosedNotice', async () => {
    complete.mockResolvedValue({ ok: false, status: 409, code: 'Community.RegistrationClosed', errors: {} });
    const root = await render('/account/register/google');

    await submit(root, 'newuser');

    expect(root.textContent).toContain(en['error.Community.RegistrationClosed']);
  });

  it('submit_ValidUserName_CallsCompleteForTheProviderAndPushesTheReturnUrl', async () => {
    complete.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await render('/account/register/oidc?returnUrl=%2Fwelcome');

    await submit(root, 'newuser', 'Jane');

    expect(complete).toHaveBeenCalledWith('oidc', { userName: 'newuser', firstName: 'Jane', familyName: 'Hopper' });
    await vi.waitFor(() => expect(router.currentRoute.value.path).toBe('/welcome'));
  });

  it('submit_Success_RefreshesTheSessionBeforeNavigating', async () => {
    complete.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await render('/account/register/oidc?returnUrl=%2Fwelcome');
    let pathWhenRefreshed = '';
    refresh.mockImplementation(async () => {
      pathWhenRefreshed = router.currentRoute.value.path;
      await new Promise((resolve) => setTimeout(resolve, 5));
    });

    await submit(root, 'newuser');

    await vi.waitFor(() => expect(router.currentRoute.value.path).toBe('/welcome'));
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(pathWhenRefreshed).toBe('/account/register/oidc');
  });

  it('submit_Failure_DoesNotRefreshTheSession', async () => {
    complete.mockResolvedValue({ ok: false, status: 409, code: 'Account.UserNameTaken', errors: {} });
    const root = await render('/account/register/oidc');

    await submit(root, 'taken');

    expect(refresh).not.toHaveBeenCalled();
  });

  it('submit_OffSiteReturnUrl_GoesHomeInstead', async () => {
    complete.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await render('/account/register/google?returnUrl=https%3A%2F%2Fevil.example%2F');

    await submit(root, 'newuser');

    expect(complete).toHaveBeenCalledWith('google', { userName: 'newuser', firstName: 'Grace', familyName: 'Hopper' });
    await vi.waitFor(() => expect(router.currentRoute.value.path).toBe('/'));
  });

  it('submit_EmptyUserName_IsRefusedBeforeTheCall', async () => {
    const root = await render('/account/register/oidc');

    await submit(root, '');

    expect(complete).not.toHaveBeenCalled();
    expect(root.textContent).toContain(en['common.field.required']);
  });

  it('submit_TakenUserName_ShowsTheTakenMessageOnTheField', async () => {
    complete.mockResolvedValue({ ok: false, status: 409, code: 'Account.UserNameTaken', errors: {} });
    const root = await render('/account/register/oidc');

    await submit(root, 'taken');

    expect(root.querySelector('#ext-user-name-error')?.textContent).toBe(en['error.Account.UserNameTaken']);
  });

  // GOOG3: a default community that takes registrations: its name and terms show, and the versions go with the completion.
  it('submit_DefaultCommunity_ShowsTheTermsRefusesWithoutAcceptanceAndSendsTheVersions', async () => {
    registrationPage.mockResolvedValue({ ok: true, status: 200, data: withCommunity });
    complete.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await render('/account/register/google?returnUrl=%2Fwelcome');
    await reloadRegistration();

    expect(root.textContent).toContain('Front Community');
    expect(root.querySelector('[data-testid="general-terms"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="community-terms"]')).not.toBeNull();

    await submit(root, 'newuser');
    expect(complete).not.toHaveBeenCalled();
    expect(root.textContent).toContain(en['account.register.termsRequired']);

    const box = root.querySelector<HTMLInputElement>('#ext-terms')!;
    box.checked = true;
    box.dispatchEvent(new Event('change'));
    await submit(root, 'newuser');

    expect(complete).toHaveBeenCalledWith('google', {
      userName: 'newuser', firstName: 'Grace', familyName: 'Hopper', generalTermsVersion: 2, communityTermsVersion: 5,
    });
  });

  it('render_NoDefaultCommunity_ShowsNoTermsAndSendsNoVersions', async () => {
    complete.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await render('/account/register/google');
    await reloadRegistration();

    expect(root.querySelector('[data-testid="general-terms"]')).toBeNull();
    expect(root.querySelector('#ext-terms')).toBeNull();
    expect(root.querySelector('[data-testid="community-chip"]')).toBeNull();

    await submit(root, 'newuser');

    expect(complete).toHaveBeenCalledWith('google', { userName: 'newuser', firstName: 'Grace', familyName: 'Hopper' });
  });

  it('submit_TermsOutdated_ClearsTheAcceptanceAndShowsTheNotice', async () => {
    registrationPage.mockResolvedValue({ ok: true, status: 200, data: withCommunity });
    complete.mockResolvedValue({ ok: false, status: 409, code: 'Terms.Outdated', errors: {} });
    const root = await render('/account/register/google');
    await reloadRegistration();
    const box = root.querySelector<HTMLInputElement>('#ext-terms')!;
    box.checked = true;
    box.dispatchEvent(new Event('change'));

    await submit(root, 'newuser');

    await vi.waitFor(() => expect(root.textContent).toContain(en['error.Terms.Outdated']));
    expect(root.querySelector<HTMLInputElement>('#ext-terms')!.checked).toBe(false);
  });
});
