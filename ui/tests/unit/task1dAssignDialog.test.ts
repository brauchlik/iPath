// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';

const candidate = (userId: string, name: string, match: string, openReviewTasks: number, excluded: string | null = null) => ({
  userId, name, organisation: 'Example Lab', match, openReviewTasks, lastGivenOn: null, excluded, isModerator: match === 'moderator',
});
const candidates = [
  candidate('a', 'Ada Specialist', 'specialist', 0),
  candidate('b', 'Ben Generalist', 'generalist', 2),
  candidate('c', 'Cleo Moderator', 'moderator', 0),
  candidate('d', 'Dan Decliner', 'generalist', 0, 'declined'),
  candidate('e', 'Eve Owner', 'specialist', 0, 'owner'),
];

const getTaskCandidates = vi.fn(async () => ({ ok: true, status: 200, data: { candidates } }));
const startTask = vi.fn(async () => ({ ok: true, status: 201, data: {} }));
vi.mock('../../src/api/tasks', () => ({ getTaskCandidates, startTask }));
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }), getGroup: vi.fn(async () => ({ ok: true, status: 200, data: { tasks: { effectiveStrategy: 'Moderated' } } })) }));

const { default: TaskAssignDialog } = await import('../../src/components/TaskAssignDialog.vue');

// jsdom has no modal <dialog>.
HTMLDialogElement.prototype.showModal = function showModal() { this.setAttribute('open', ''); };
HTMLDialogElement.prototype.close = function close() { this.removeAttribute('open'); };

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  vi.clearAllMocks();
});

async function open(types: string[]) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(TaskAssignDialog, { caseId: 'case-1', groupId: 'g', ownerId: 'e', types });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as Record<string, string> } }));
  app.mount(root);
  mounted.push({ app, root });
  for (let i = 0; i < 6; i++) await nextTick();
  return document.body;
}

describe('the Assign dialog and the candidate list', () => {
  it('review_ListsTheServersOrder_WithMatchAndWorkload_HidesTheExcludedUntilAsked', async () => {
    const body = await open(['DiagnosticReview']);

    expect(getTaskCandidates).toHaveBeenCalledWith('case-1');
    const names = () => [...body.querySelectorAll('[data-testid="task-people"] .pn')].map((n) => n.textContent);
    expect(names()).toEqual(['Ada Specialist', 'Ben Generalist', 'Cleo Moderator']);
    const rows = body.querySelectorAll('[data-testid="task-people"] li');
    expect(rows[0]?.textContent).toContain('Matches the body site');
    expect(rows[1]?.textContent).toContain('2 open tasks');
    expect(rows[2]?.textContent).toContain('Moderator');

    body.querySelector<HTMLInputElement>('[data-testid="task-show-excluded"]')!.click();
    await nextTick();
    expect(names()).toEqual(['Ada Specialist', 'Ben Generalist', 'Cleo Moderator', 'Dan Decliner', 'Eve Owner']);
    const radios = [...body.querySelectorAll<HTMLInputElement>('[data-testid="task-people"] input[type="radio"]')];
    expect(radios.map((r) => r.disabled)).toEqual([false, false, false, false, true]);
  });

  it('followUp_NeedsNoList_AndAsksNoCandidates', async () => {
    const body = await open(['FollowUp']);

    expect(getTaskCandidates).not.toHaveBeenCalled();
    expect(body.querySelector('[data-testid="task-people"]')).toBeNull();
    expect(body.querySelector('[data-testid="task-followup-note"]')).not.toBeNull();
  });
});
