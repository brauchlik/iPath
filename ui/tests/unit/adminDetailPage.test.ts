// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file */
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, type App } from 'vue';
import { createI18n } from 'vue-i18n';

vi.mock('../../src/components/AppShell.vue', () => ({ default: defineComponent({ setup: (_, { slots }) => () => h('div', { class: 'shell' }, slots.default?.()) }) }));
vi.mock('../../src/pages/NotFoundPage.vue', () => ({ default: { render: () => h('p', { 'data-testid': 'not-found' }) } }));

const { default: AdminDetailPage } = await import('../../src/admin/AdminDetailPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

function render(props: Record<string, unknown>) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: { common: { loading: 'Loading' }, admin: { desktopOnly: 'Desktop only' } } } });
  const app = createApp({ render: () => h(AdminDetailPage, props as never, { default: () => h('p', { 'data-testid': 'content' }, 'body') }) });
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  return root;
}

describe('AdminDetailPage', () => {
  it('status_NotFound_ShowsTheNotFoundPageOnly', () => {
    const root = render({ status: 'notFound' });
    expect(root.querySelector('[data-testid="not-found"]')).not.toBeNull();
    expect(root.querySelector('main')).toBeNull();
  });

  it('status_Loading_ShowsTheBusyLineWithoutContent', () => {
    const root = render({ status: 'loading' });
    expect(root.querySelector('[aria-busy="true"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="content"]')).toBeNull();
  });

  it('status_ErrorWithMessage_ShowsTheAlert', () => {
    const root = render({ status: 'error', error: 'Boom' });
    expect(root.querySelector('[role="alert"]')?.textContent).toBe('Boom');
  });

  it('status_Ready_ShowsTheSlotAndDesktopNoteOnlyWhenAsked', () => {
    const plain = render({ status: 'ready' });
    expect(plain.querySelector('[data-testid="content"]')).not.toBeNull();
    expect(plain.querySelector('.deskonly')).toBeNull();
    const desk = render({ status: 'ready', desktopOnly: true, testid: 'admin-x' });
    expect(desk.querySelector('main.adminpage[data-testid="admin-x"] .deskonly')).not.toBeNull();
  });
});
