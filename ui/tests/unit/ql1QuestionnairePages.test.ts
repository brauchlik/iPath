// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file -- the pages under test and a blank route */
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import PrimeVue from 'primevue/config';
import { createMemoryHistory, createRouter, RouterView } from 'vue-router';
import { createQuestionnaire } from '../../src/api/questionnaires';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import NewQuestionnaireForm from '../../src/questionnaires/NewQuestionnaireForm.vue';

vi.mock('../../src/components/AppShell.vue', () => ({ default: defineComponent({ setup: (_, { slots }) => () => h('div', { class: 'shell' }, slots.default?.()) }) }));
vi.mock('../../src/pages/NotFoundPage.vue', () => ({ default: { render: () => h('p', { 'data-testid': 'not-found' }) } }));

const { default: AdminQuestionnairePage } = await import('../../src/pages/AdminQuestionnairePage.vue');
const { default: AdminQuestionnairesPage } = await import('../../src/pages/AdminQuestionnairesPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 10; i++) await nextTick();
  await new Promise((resolve) => setTimeout(resolve, 0));
  for (let i = 0; i < 10; i++) await nextTick();
};

async function mountPage(page: unknown, path: string, routePath: string) {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: routePath, component: page as never }, { path: '/:rest(.*)', component: { render: () => null } }] });
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(RouterView) });
  app.use(PrimeVue, { unstyled: true })
    .use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).use(router);
  await router.push(path);
  app.mount(root);
  mounted.push({ app, root });
  await flush();
  return root;
}

afterEach(() => {
  mounted.splice(0).forEach(({ app, root }) => {
    app.unmount();
    root.remove();
  });
  vi.unstubAllGlobals();
});

const version = { number: 2, status: 'Active', itemCount: 4, fileName: 'f.json', uploadedOn: '2026-11-01T10:00:00Z', uploadedBy: null, uploadedByName: 'Admin' };
const detail = (over: Record<string, unknown>) => ({
  id: 'q1', fhirId: 'lymph', name: 'Lymph node', usage: 'CaseDescription', bodySites: [], textMode: 'AnswerList', templates: [], active: true, revision: 1, sortOrder: 0,
  createdOn: '2026-11-01T10:00:00Z', modifiedOn: '2026-11-01T10:00:00Z', modifiedBy: null, modifiedByName: 'Admin', currentVersion: version, usedBy: [], usageCounts: [], ...over,
});

function serve(routes: Record<string, unknown>) {
  vi.stubGlobal('fetch', (input: string) => {
    const path = String(input).split('?')[0]!;
    const body = routes[path];
    return Promise.resolve(new Response(JSON.stringify(body ?? {}), { status: body === undefined ? 404 : 200, headers: { 'Content-Type': 'application/json' } }));
  });
}

const zeroCounts = ['CaseDescription', 'Annotation', 'FollowUp', 'FinalAssessment'].map((usage) => ({ usage, communities: 0, groups: 0 }));

describe('Usage tab of a questionnaire', () => {
  it('usageTab_RealCounts_ShowTheServersNumbersAndTheOwnersBehindThem', async () => {
    serve({
      '/api/admin/questionnaires/q1': detail({
        usageCounts: [
          { usage: 'CaseDescription', communities: 7, groups: 0 }, { usage: 'Annotation', communities: 0, groups: 13 },
          { usage: 'FollowUp', communities: 0, groups: 0 }, { usage: 'FinalAssessment', communities: 0, groups: 0 },
        ],
        usedBy: [
          { kind: 'Community', id: 'c9', name: 'Zurich', usage: 'CaseDescription', communityId: 'c9' },
          { kind: 'Group', id: 'g4', name: 'Bone group', usage: 'Annotation', communityId: 'c9' },
        ],
      }),
      '/api/admin/questionnaires/q1/versions': [version],
      '/api/admin/questionnaires/q1/download': { resourceType: 'Questionnaire', item: [] },
    });

    const root = await mountPage(AdminQuestionnairePage, '/admin/questionnaires/q1/usage', '/admin/questionnaires/:id/:tab?');

    const rows = [...root.querySelectorAll('[data-testid="q-usage-count"]')].map((r) => [...r.querySelectorAll('td')].map((td) => td.textContent).join(' '));
    expect(rows).toEqual(['Case description 7 0', 'Annotation 0 13', 'Follow-up 0 0', 'Final assessment 0 0']);
    const owners = [...root.querySelectorAll('[data-testid="q-used-by-row"] a')].map((a) => [a.textContent, a.getAttribute('href')]);
    expect(owners).toEqual([['Zurich', '/admin/communities/c9'], ['Bone group', '/admin/groups/g4']]);
  });

  it('usageTab_NothingLinked_ShowsZeroesAndNoneNeverTheOldSampleNumbers', async () => {
    serve({
      '/api/admin/questionnaires/q1': detail({ usageCounts: zeroCounts }),
      '/api/admin/questionnaires/q1/versions': [version],
      '/api/admin/questionnaires/q1/download': { resourceType: 'Questionnaire', item: [] },
    });

    const root = await mountPage(AdminQuestionnairePage, '/admin/questionnaires/q1/usage', '/admin/questionnaires/:id/:tab?');

    expect(root.querySelector('[data-testid="q-used-by-none"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="q-usage-preview"]')).toBeNull();
    const text = root.querySelector('[data-testid="panel-usage"]')!.textContent!;
    for (const sample of ['418', 'Community A', 'Group B', '212']) expect(text).not.toContain(sample);
  });
});

describe('Used by column of the questionnaire list', () => {
  it('usedBy_Rows_ShowEachOwnerOnceAsALinkToItsAdminPageAndNoneAsNotUsed', async () => {
    const row = (id: string, usedBy: unknown[]) => ({ id, fhirId: id, name: `Q ${id}`, usage: 'CaseDescription', active: true, versionNumber: 1, modifiedOn: '2026-11-01T10:00:00Z', usedBy });
    serve({
      '/api/admin/questionnaires': {
        items: [
          row('q1', [
            { kind: 'Community', id: 'c9', name: 'Zurich', usage: 'CaseDescription', communityId: 'c9' },
            { kind: 'Community', id: 'c9', name: 'Zurich', usage: 'Annotation', communityId: 'c9' },
            { kind: 'Group', id: 'g4', name: 'Bone group', usage: 'Annotation', communityId: 'c9' },
          ]),
          row('q2', []),
        ],
        page: 1, pageSize: 25, totalCount: 2,
      },
    });

    const root = await mountPage(AdminQuestionnairesPage, '/admin/questionnaires', '/admin/questionnaires');

    const links = [...root.querySelectorAll('[data-testid="used-by-link"]')].map((a) => [a.textContent, a.getAttribute('href')]);
    expect(links).toEqual([['Zurich', '/admin/communities/c9'], ['Bone group', '/admin/groups/g4']]);
    expect(root.querySelectorAll('[data-testid="used-by-none"]')).toHaveLength(1);
  });
});

describe('New questionnaire form (R37)', () => {
  const mountForm = (over: Record<string, unknown> = {}) => {
    const root = document.createElement('div');
    document.body.append(root);
    const events: { name: string; value?: unknown }[] = [];
    const app = createApp({
      render: () => h(NewQuestionnaireForm, {
        fileName: 'lymph.json', initialId: 'lymph', initialName: 'Lymph', ...over,
        onCreate: (value: unknown) => events.push({ name: 'create', value }), onCancel: () => events.push({ name: 'cancel' }),
      }),
    });
    app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).mount(root);
    mounted.push({ app, root });
    return { root, events };
  };
  const create = (root: HTMLElement) => root.querySelector<HTMLButtonElement>('[data-testid="new-questionnaire-create"]')!;

  it('form_NoUsageChosen_CreateIsDisabledAndSubmitSendsNothing', async () => {
    const { root, events } = mountForm();
    const select = root.querySelector<HTMLSelectElement>('[data-testid="new-questionnaire-usage"]')!;

    expect(select.required).toBe(true);
    expect(select.value).toBe('');
    expect([...select.options].map((o) => o.textContent)).toEqual(['Choose a usage…', 'Case description', 'Annotation', 'Follow-up', 'Final assessment']);
    expect(create(root).disabled).toBe(true);
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();

    expect(events).toEqual([]);
  });

  it('form_UsageChosen_EnablesCreateAndSendsTheEnumName', async () => {
    const { root, events } = mountForm();
    const select = root.querySelector<HTMLSelectElement>('[data-testid="new-questionnaire-usage"]')!;

    select.value = 'FollowUp';
    select.dispatchEvent(new Event('change'));
    await flush();
    expect(create(root).disabled).toBe(false);
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();

    expect(events).toEqual([{ name: 'create', value: { fhirId: 'lymph', name: 'Lymph', usage: 'FollowUp' } }]);
  });

  it('form_EmptyFhirId_CreateStaysDisabledEvenWithAUsage', async () => {
    const { root } = mountForm({ initialId: '' });
    const select = root.querySelector<HTMLSelectElement>('[data-testid="new-questionnaire-usage"]')!;
    select.value = 'Annotation';
    select.dispatchEvent(new Event('change'));
    await flush();

    expect(create(root).disabled).toBe(true);
  });

  it('createQuestionnaire_Always_SendsTheUsageInTheQuery', async () => {
    const opened: string[] = [];
    class FakeXhr {
      upload = {} as { onprogress?: unknown };
      status = 201;
      responseText = '{"id":"n1","fhirId":"lymph","name":"Lymph","itemCount":1}';
      onload: (() => void) | null = null;
      onerror: (() => void) | null = null;
      open(_method: string, url: string) { opened.push(url); }
      setRequestHeader() { /* not needed */ }
      send() { this.onload?.(); }
    }
    vi.stubGlobal('XMLHttpRequest', FakeXhr);

    const result = await createQuestionnaire(new File(['{}'], 'q.json'), 'lymph', 'Lymph', 'FinalAssessment');

    expect(result.ok).toBe(true);
    const query = new URLSearchParams(opened[0]!.split('?')[1]);
    expect(opened[0]).toMatch(/^\/api\/admin\/questionnaires\?/);
    expect(query.get('usage')).toBe('FinalAssessment');
    expect(query.get('fhirId')).toBe('lymph');
    expect(query.get('name')).toBe('Lymph');
  });
});
