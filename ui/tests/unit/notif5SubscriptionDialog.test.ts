// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App, type Slots } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter } from 'vue-router';
import en from '../../src/locales/en.json';

// NOTIF5: the group dialog has an e-mail switch for each of the three events; the two comment switches load from the answer and are saved as the group's own choice.
const item = {
  groupId: 'g1', groupName: 'Group', communityName: 'Community',
  sources: { newCase: true, commentOnAnyCase: false, commentOnMyCase: true, newCaseMail: false, newCaseContent: true, commentOnAnyCaseMail: false, commentOnMyCaseMail: true },
  useProfileFilter: true, filterCodes: [], effectiveFilterCodes: [], dailySummary: false, isDefault: false,
  caseTypes: [], effectiveCaseTypes: [], groupCaseTypes: [], mailUsesProfile: true, contentUsesProfile: true, communityAllowsContent: true,
};
const put = vi.fn(async () => ({ ok: true, data: item }));
vi.mock('../../src/api/notifications', () => ({
  getGroupSubscriptions: async () => ({ ok: true, data: [item] }),
  putGroupSubscription: (...args: unknown[]) => put(...(args as [])),
  deleteGroupSubscription: async () => ({ ok: true }),
}));
vi.mock('../../src/content/valueSets', () => ({ defaultValueSet: { topography: 't' }, ensureTitles: async () => undefined, labelOf: (_v: string, _l: string, code: string) => code }));
vi.mock('../../src/components/ModalDialog.vue', () => ({
  default: (_props: unknown, { slots }: { slots: Slots }) => h('div', [slots.default?.(), slots.footer?.({ close: () => undefined })]),
}));

const { default: SubscriptionDialog } = await import('../../src/components/SubscriptionDialog.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  put.mockClear();
});

async function open() {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(SubscriptionDialog, { groupId: 'g1', groupName: 'Group' });
  app.use(createRouter({ history: createMemoryHistory(), routes: [{ path: '/:p(.*)*', component: { render: () => null } }] }));
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en } }));
  app.mount(root);
  mounted.push({ app, root });
  for (let i = 0; i < 6; i++) await nextTick();
  return root;
}

const sw = (root: HTMLElement, id: string) => root.querySelector<HTMLButtonElement>(`[data-testid="${id}"]`);

describe('NOTIF5 subscription dialog', () => {
  it('shows an e-mail switch for each event, loaded from the answer, and no "App only" text', async () => {
    const root = await open();

    expect(sw(root, 'sub-new-case-mail')?.getAttribute('aria-checked')).toBe('false');
    expect(sw(root, 'sub-any-comment-mail')?.getAttribute('aria-checked')).toBe('false');
    expect(sw(root, 'sub-my-comment-mail')?.getAttribute('aria-checked')).toBe('true');
    expect(root.textContent).not.toContain('App only');
  });

  it('saves both comment e-mail choices', async () => {
    const root = await open();
    sw(root, 'sub-any-comment-mail')!.click();
    sw(root, 'sub-my-comment-mail')!.click();
    await nextTick();
    sw(root, 'sub-save')!.click();
    for (let i = 0; i < 4; i++) await nextTick();

    expect(put).toHaveBeenCalledTimes(1);
    const [groupId, values] = put.mock.calls[0] as unknown as [string, { sources: Record<string, boolean>; mailUsesProfile: boolean }];
    expect(groupId).toBe('g1');
    expect(values.sources.commentOnAnyCaseMail).toBe(true);
    expect(values.sources.commentOnMyCaseMail).toBe(false);
    expect(values.mailUsesProfile).toBe(true);
  });
});
