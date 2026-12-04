// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App, type FunctionalComponent } from 'vue';
import { createI18n } from 'vue-i18n';

const items = ref<unknown[]>([]);
const unread = ref<{ total: number; messages: number; cases: number; tasksWaiting?: number }>({ total: 1, messages: 0, cases: 1, tasksWaiting: 2 });
vi.mock('../../src/notifications/useNotifications', () => ({
  useNotifications: () => ({
    unread, items, nextCursor: ref(null), filter: ref('All'), loadState: ref('ready'), loadingMore: ref(false),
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

const row = (kind: string, caseId: string | null) => ({
  id: 'n1', kind, text: null, actor: { userId: 'u', userName: 'Mod', city: null }, caseId, caseTitle: 'Case A', groupId: 'g', groupName: 'Group', createdOn: '2026-11-23T10:00:00Z', read: false,
});

async function bell(item: unknown) {
  items.value = [item];
  const root = document.createElement('div');
  document.body.append(root);
  const messages = {
    en: {
      'shell.notifications.task.TaskAssigned': '{name} assigned {title} to you', 'shell.notifications.task.TaskUnassigned': 'Nobody left for {title}',
      'shell.notifications.taskHidden': 'A task changed', 'shell.tasks.waitingBadge': '{n} task waiting for me | {n} tasks waiting for me',
    },
  };
  const app = createApp({ render: () => h(NotificationBell, { accountId: 'a' }) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages }));
  app.component('RouterLink', RouterLinkStub);
  app.mount(root);
  mounted.push({ app, root });
  root.querySelector<HTMLButtonElement>('[data-testid="bell"]')?.click();
  for (let i = 0; i < 5; i++) await nextTick();
  return root;
}

describe('the bell and the task kinds', () => {
  it('aTaskRow_HasItsOwnText_AndOpensTheCase', async () => {
    const root = await bell(row('TaskAssigned', 'c-1'));

    const link = root.querySelector('a.line');
    expect(link?.getAttribute('href')).toBe('/cases/c-1');
    expect(link?.textContent).toBe('Mod assigned Case A to you');
  });

  it('aTaskRowOfACaseTheReaderCannotSee_IsHiddenText', async () => {
    const root = await bell(row('TaskUnassigned', null));

    expect(root.querySelector('a.line')).toBeNull();
    expect(root.querySelector('span.line')?.textContent).toBe('A task changed');
  });

  it('tasksWaiting_ShowsTheBadgeLinkingToMyTasks_AndIsLeftOutAtZero', async () => {
    const root = await bell(row('TaskAssigned', 'c-1'));
    const badge = root.querySelector('[data-testid="notifications-tasks-waiting"]');
    expect(badge?.getAttribute('href')).toBe('/my/tasks');
    expect(badge?.textContent?.trim()).toBe('2 tasks waiting for me');

    unread.value = { total: 1, messages: 0, cases: 1 };
    await nextTick();
    expect(root.querySelector('[data-testid="notifications-tasks-waiting"]')).toBeNull();
  });
});
