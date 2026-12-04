// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App, type FunctionalComponent } from 'vue';
import { createI18n } from 'vue-i18n';

const items = ref<unknown[]>([]);
vi.mock('../../src/notifications/useNotifications', () => ({
  useNotifications: () => ({
    unread: ref({ total: 1, messages: 0, cases: 1 }), items, nextCursor: ref(null), filter: ref('All'), loadState: ref('ready'), loadingMore: ref(false),
    arrived: ref(null), arrivals: ref(0), refreshCount: vi.fn(), load: vi.fn(), loadMore: vi.fn(), markRead: vi.fn(), markAll: vi.fn(), remove: vi.fn(), start: vi.fn(), stop: vi.fn(),
  }),
}));

const { default: NotificationBell } = await import('../../src/components/NotificationBell.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

const RouterLinkStub: FunctionalComponent<{ to: string }> = (props, { slots }) => h('a', { href: props.to }, slots.default?.());
RouterLinkStub.props = { to: { type: String, required: true } };

const row = (caseId: string | null, caseTitle: string | null) => ({
  id: 'n1', kind: 'CaseComment', text: null, actor: null, caseId, caseTitle, groupId: 'g', groupName: 'Group', createdOn: '2026-11-23T10:00:00Z', read: false,
});

async function bell(item: unknown) {
  items.value = [item];
  const root = document.createElement('div');
  document.body.append(root);
  const messages = { en: { 'shell.case.untitledPublished': 'Untitled case', 'shell.notifications.commentedHidden': 'hidden comment', 'shell.notifications.commented': '{name} on {title}' } };
  const app = createApp({ render: () => h(NotificationBell, { accountId: 'a' }) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages }));
  app.component('RouterLink', RouterLinkStub);
  app.mount(root);
  mounted.push({ app, root });
  root.querySelector<HTMLButtonElement>('[data-testid="bell"]')?.click();
  for (let i = 0; i < 5; i++) await nextTick();
  return root;
}

describe('the bell and a case without a title', () => {
  it('a published case with an empty title is still linked, under the neutral name', async () => {
    const root = await bell(row('c-1', ''));

    const link = root.querySelector('a.line');
    expect(link?.getAttribute('href')).toBe('/cases/c-1');
    expect(link?.textContent).toContain('Untitled case');
  });

  it('a case the server does not name (no caseId) is hidden', async () => {
    const root = await bell(row(null, null));

    expect(root.querySelector('a.line')).toBeNull();
    expect(root.querySelector('span.line')?.textContent).toBe('hidden comment');
  });
});
