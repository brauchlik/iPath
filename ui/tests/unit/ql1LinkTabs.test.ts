// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file -- a page hosting the tab and a blank route */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, type App, type Component } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, RouterView, type Router } from 'vue-router';
import CommunityQuestionnairesTab from '../../src/admin/CommunityQuestionnairesTab.vue';
import GroupQuestionnairesTab from '../../src/admin/GroupQuestionnairesTab.vue';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

// QL1: the link editor inside the community and the group tab, against a small fake server that keeps the shared settings version.
type Usage = 'CaseDescription' | 'Annotation' | 'FollowUp' | 'FinalAssessment';
interface Link { questionnaireId: string; name: string; active: boolean; currentVersion: number; bodySites: string[]; bodySiteFilter: string[] | null }
const usageNames: Usage[] = ['CaseDescription', 'Annotation', 'FollowUp', 'FinalAssessment'];
const link = (id: string, over: Partial<Link> = {}): Link => ({ questionnaireId: id, name: `Form ${id}`, active: true, currentVersion: 3, bodySites: ['C77', 'C42'], bodySiteFilter: null, ...over });
const choice = (id: string) => ({ id, name: `Form ${id}`, currentVersion: 3, bodySites: ['C77', 'C42'] });

interface Server {
  version: number;
  own: Record<Usage, Link[]>;
  inherited: Record<Usage, Link[]>;
  group: boolean;
  generalForm: string | null;
  refuse: { match: (call: Call) => boolean; status: number; code: string } | null;
}
interface Call { method: string; url: string; body: Record<string, unknown> | null }
const calls: Call[] = [];
let server: Server;
const empty = (): Record<Usage, Link[]> => ({ CaseDescription: [], Annotation: [], FollowUp: [], FinalAssessment: [] });

const linksView = () => ({
  version: server.version,
  usages: usageNames.map((usage) => ({
    usage,
    links: server.own[usage],
    inherits: server.group ? server.own[usage].length === 0 : null,
    inheritedLinks: server.group ? server.inherited[usage] : null,
    choices: ['a', 'b', 'c', 'd'].map(choice),
  })),
});

vi.stubGlobal('fetch', (input: string, init?: RequestInit) => {
  const call: Call = { method: init?.method ?? 'GET', url: String(input), body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null };
  calls.push(call);
  const json = (status: number, body: unknown) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': status < 300 ? 'application/json' : 'application/problem+json' } }));
  if (server.refuse?.match(call)) return json(server.refuse.status, { code: server.refuse.code });
  if (call.url.endsWith('/questionnaire-links')) {
    if (call.method === 'PUT') {
      const body = call.body as { version: number; usage: Usage; links: { questionnaireId: string; bodySiteFilter?: string[] | null }[] };
      if (body.version !== server.version) return json(409, { code: 'Conflict.Concurrency' });
      server.own[body.usage] = body.links.map((l) => link(l.questionnaireId, { bodySiteFilter: l.bodySiteFilter ?? null }));
      server.version += 1;
    }

    return json(200, linksView());
  }

  if (call.url.endsWith('/general-form')) {
    if (call.method === 'PUT') {
      server.generalForm = (call.body as { questionnaireId: string | null }).questionnaireId;
      server.version += 1;
    }

    return json(200, { questionnaireId: server.generalForm, name: null, choices: [{ id: 'gf1', name: 'General one' }, { id: 'gf2', name: 'General two' }] });
  }

  return json(404, {});
});

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 10; i++) await nextTick();
  await new Promise((resolve) => setTimeout(resolve, 0));
  for (let i = 0; i < 10; i++) await nextTick();
};

let router: Router;
async function mount(tab: Component, props: Record<string, unknown>, emitted: unknown[][] = []) {
  const Page = defineComponent({ setup: () => () => h(tab, { ...props, onSaved: (...args: unknown[]) => emitted.push(args) }) });
  router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/tab', component: Page }, { path: '/elsewhere', component: { render: () => null } }] });
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(RouterView) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } })).use(router);
  await router.push('/tab');
  app.mount(root);
  mounted.push({ app, root });
  await flush();
  return root;
}

beforeEach(() => {
  server = { version: 10, own: empty(), inherited: empty(), group: false, generalForm: null, refuse: null };
});

afterEach(() => {
  mounted.splice(0).forEach(({ app, root }) => {
    app.unmount();
    root.remove();
  });
  calls.length = 0;
  vi.restoreAllMocks();
});

const section = (root: HTMLElement, usage: Usage) => root.querySelector<HTMLElement>(`[data-testid="links-${usage}"]`)!;
const names = (el: HTMLElement) => [...el.querySelectorAll('[data-testid="link-name"]')].map((n) => n.textContent);
async function click(el: Element | null) {
  (el as HTMLElement).click();
  await flush();
}

async function pick(root: HTMLElement, usage: Usage, id: string) {
  const select = section(root, usage).querySelector<HTMLSelectElement>('[data-testid="link-pick"]')!;
  select.value = id;
  select.dispatchEvent(new Event('change'));
  await flush();
  await click(section(root, usage).querySelector('[data-testid="link-add"]'));
}

async function chooseGeneral(root: HTMLElement, id: string | null) {
  const select = root.querySelector<HTMLSelectElement>('[data-testid="gf-select"]')!;
  select.selectedIndex = id === null ? 0 : [...select.options].findIndex((o) => o.value === id);
  select.dispatchEvent(new Event('change'));
  await flush();
}

const puts = () => calls.filter((c) => c.method === 'PUT');
const saveButton = (root: HTMLElement, id: string) => root.querySelector<HTMLButtonElement>(`[data-testid="${id}"]`)!;

describe('community links', () => {
  it('editor_Add_ListsOnlyUnlinkedChoicesAndAppendsTheRow', async () => {
    server.own.Annotation = [link('a')];
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    const options = () => [...section(root, 'Annotation').querySelectorAll('[data-testid="link-pick"] option')].map((o) => o.textContent);
    expect(options()).toEqual(['Add a questionnaire…', 'Form b', 'Form c', 'Form d']);

    await pick(root, 'Annotation', 'c');

    expect(names(section(root, 'Annotation'))).toEqual(['Form a', 'Form c']);
    expect(options()).not.toContain('Form c');
    expect(saveButton(root, 'gf-save').disabled).toBe(false);
  });

  it('editor_RemoveAndReorder_ChangeTheListInPlace', async () => {
    server.own.FollowUp = [link('a'), link('b'), link('c')];
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    const el = section(root, 'FollowUp');

    await click(el.querySelectorAll('[data-testid="link-down"]')[0]!);
    expect(names(el)).toEqual(['Form b', 'Form a', 'Form c']);
    await click(el.querySelectorAll('[data-testid="link-up"]')[2]!);
    expect(names(el)).toEqual(['Form b', 'Form c', 'Form a']);
    await click(el.querySelectorAll('[data-testid="link-remove"]')[0]!);
    expect(names(el)).toEqual(['Form c', 'Form a']);
    expect(el.querySelectorAll('[data-testid="link-up"]')[0]!.hasAttribute('disabled')).toBe(true);
  });

  it('editor_InactiveLinkedQuestionnaire_IsMarkedAsInactiveAndStaysInTheSavedList', async () => {
    server.own.CaseDescription = [link('a'), link('b', { active: false })];
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });

    expect(section(root, 'CaseDescription').querySelectorAll('[data-testid="link-inactive"]')).toHaveLength(1);
    await pick(root, 'CaseDescription', 'c');
    await click(saveButton(root, 'gf-save'));

    expect(puts()).toHaveLength(1);
    expect((puts()[0]!.body!.links as { questionnaireId: string }[]).map((l) => l.questionnaireId)).toEqual(['a', 'b', 'c']);
  });

  it('editor_BodySiteFilter_IsSentAndEmptyMeansNoFilter_AndThereIsNoVersionChoice', async () => {
    server.own.CaseDescription = [link('a'), link('b')];
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    const rows = section(root, 'CaseDescription').querySelectorAll('[data-testid="link-row"]');
    await click(rows[0]!.querySelector('[data-testid="link-site"]'));
    expect(rows[0]!.querySelector('[data-testid="link-version"]')).toBeNull();

    await click(saveButton(root, 'gf-save'));

    expect(puts()[0]!.body).toEqual({
      version: 10, usage: 'CaseDescription',
      links: [{ questionnaireId: 'a', bodySiteFilter: ['C77'] }, { questionnaireId: 'b', bodySiteFilter: null }],
    });
  });

  it('editor_Sites_AreOneTableRowEach_AndAllRegionsShowsOnlyWhileNoSiteIsChosen', async () => {
    server.own.CaseDescription = [link('a'), link('b', { bodySiteFilter: ['C42'] })];
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    const el = section(root, 'CaseDescription');
    const rows = el.querySelectorAll('[data-testid="link-row"]');
    const all = (row: Element) => row.querySelector('[data-testid="link-sites-all"]')?.textContent ?? null;

    expect(el.querySelectorAll('table [data-testid="link-row"]')).toHaveLength(2);
    expect(all(rows[0]!)).toBe('All regions');
    expect(all(rows[1]!)).toBeNull();
    expect([...rows[1]!.querySelectorAll('[data-testid="link-site"]')].map((b) => b.getAttribute('aria-pressed'))).toEqual(['false', 'true']);

    await click(rows[0]!.querySelector('[data-testid="link-site"]'));
    expect(all(rows[0]!)).toBeNull();
    await click(rows[1]!.querySelectorAll('[data-testid="link-site"]')[1]!);
    expect(all(rows[1]!)).toBe('All regions');
  });

  it('save_LinksAndGeneralForm_SendsLinkPutsChainedOnTheVersionsAndTheGeneralFormLast', async () => {
    const emitted: unknown[][] = [];
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' }, emitted);
    await pick(root, 'FollowUp', 'a');
    await pick(root, 'CaseDescription', 'b');
    await chooseGeneral(root, 'gf2');

    await click(saveButton(root, 'gf-save'));

    expect(puts().map((c) => `${c.url.split('/').slice(-1)[0]} ${String(c.body?.usage ?? '')} ${String(c.body?.version ?? '')}`.trim())).toEqual([
      'questionnaire-links CaseDescription 10', 'questionnaire-links FollowUp 11', 'general-form',
    ]);
    expect(puts()[2]!.body).toEqual({ questionnaireId: 'gf2' });
    expect(emitted.length).toBeGreaterThan(0);
    expect(root.querySelector('[data-testid="gf-save"]')).toBeNull();
    expect(root.querySelector('[data-testid="gf-message"]')?.textContent).toBe('Questionnaire links saved. General form saved.');
  });

  it('save_AfterTheGeneralFormMovedTheVersion_TheNextLinkSaveUsesTheReloadedVersion', async () => {
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    await pick(root, 'FollowUp', 'a');
    await chooseGeneral(root, 'gf1');
    await click(saveButton(root, 'gf-save'));
    calls.length = 0;

    await pick(root, 'Annotation', 'b');
    await click(saveButton(root, 'gf-save'));

    expect(puts()[0]!.body!.version).toBe(server.version - 1);
    expect(root.querySelector('[data-testid="gf-message"]')?.classList.contains('bad')).toBe(false);
  });

  it('generalForm_OneDropDown_NoneFirstAndSelectedWhenThereIsNoGeneralForm', async () => {
    server.generalForm = null;
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });

    const select = root.querySelector<HTMLSelectElement>('[data-testid="gf-select"]')!;

    expect([...select.options].map((o) => o.textContent)).toEqual(['No General form', 'General one', 'General two']);
    expect(select.selectedIndex).toBe(0);
    expect(root.querySelectorAll('input[type="radio"]')).toHaveLength(0);
  });

  it('save_ChoosingNoGeneralForm_SendsNull', async () => {
    server.generalForm = 'gf1';
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    expect(root.querySelector<HTMLSelectElement>('[data-testid="gf-select"]')!.selectedIndex).toBe(1);

    await chooseGeneral(root, null);
    await click(saveButton(root, 'gf-save'));

    expect(puts().map((c) => c.body)).toEqual([{ questionnaireId: null }]);
  });

  it('save_OnlyTheGeneralFormChanged_SendsNoLinkPut', async () => {
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    await chooseGeneral(root, 'gf1');

    await click(saveButton(root, 'gf-save'));

    expect(puts().map((c) => c.url)).toEqual(['/api/communities/c1/general-form']);
  });

  it('save_StaleVersion_ShowsTheStaleMessageAndKeepsTheDraft', async () => {
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    await pick(root, 'FollowUp', 'a');
    server.version = 99;

    await click(saveButton(root, 'gf-save'));

    expect(root.querySelector('[data-testid="gf-message"]')?.textContent).toContain('Someone else changed this at the same moment');
    expect(names(section(root, 'FollowUp'))).toEqual(['Form a']);
  });

  it('save_SecondUsageRefused_SaysWhatWasSavedAndTheGeneralFormIsNotSent', async () => {
    server.refuse = { match: (c) => c.method === 'PUT' && c.body?.usage === 'FollowUp', status: 400, code: 'QuestionnaireLink.Duplicate' };
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    await pick(root, 'CaseDescription', 'a');
    await pick(root, 'FollowUp', 'a');
    await chooseGeneral(root, 'gf2');

    await click(saveButton(root, 'gf-save'));

    expect(puts().map((c) => String(c.body?.usage))).toEqual(['CaseDescription', 'FollowUp']);
    expect(root.querySelector('[data-testid="gf-message"]')?.textContent).toContain('A questionnaire can be linked once per usage.');
    expect(root.querySelector('[data-testid="gf-message"]')?.textContent).toContain('Some usages were saved');
  });

  it('cancel_DropsTheDraft', async () => {
    server.own.Annotation = [link('a')];
    const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
    await pick(root, 'Annotation', 'b');

    await click(root.querySelector('[data-testid="gf-cancel"]'));

    expect(names(section(root, 'Annotation'))).toEqual(['Form a']);
    expect(root.querySelector('[data-testid="gf-save"]')).toBeNull();
    expect(puts()).toHaveLength(0);
  });

  describe('unsaved changes guard', () => {
    let confirm: ReturnType<typeof vi.fn<(message?: string) => boolean>>;
    beforeEach(() => {
      confirm = vi.spyOn(window, 'confirm').mockReturnValue(false) as unknown as typeof confirm;
    });

    it('leave_WithPendingLinkChange_AsksAndStaysWhenRefused', async () => {
      const root = await mount(CommunityQuestionnairesTab, { communityId: 'c1' });
      await pick(root, 'Annotation', 'a');

      await router.push('/elsewhere');

      expect(confirm).toHaveBeenCalledTimes(1);
      expect(router.currentRoute.value.path).toBe('/tab');
    });

    it('leave_WithNothingPending_DoesNotAsk', async () => {
      await mount(CommunityQuestionnairesTab, { communityId: 'c1' });

      await router.push('/elsewhere');

      expect(confirm).not.toHaveBeenCalled();
      expect(router.currentRoute.value.path).toBe('/elsewhere');
    });
  });
});

describe('group links', () => {
  beforeEach(() => {
    server.group = true;
    server.inherited.Annotation = [link('a'), link('x', { active: false }), link('b', { bodySiteFilter: ['C77'] })];
  });

  it('inherit_NoOwnLinks_ShowsTheCommunitysListReadOnlyLabelledFromCommunity', async () => {
    const root = await mount(GroupQuestionnairesTab, { groupId: 'g1' });
    const el = section(root, 'Annotation');

    expect(el.querySelectorAll('[data-testid="link-inherited"]')).toHaveLength(3);
    expect(el.querySelector('[data-testid="links-from-community"]')?.textContent).toContain('from community');
    expect(el.querySelector('[data-testid="link-remove"]')).toBeNull();
    expect(section(root, 'FollowUp').querySelector('[data-testid="links-empty"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="gq-save"]')).toBeNull();
  });

  it('override_Switch_StartsFromACopyWithoutInactiveOnesAndSaysSo', async () => {
    const root = await mount(GroupQuestionnairesTab, { groupId: 'g1' });
    const el = section(root, 'Annotation');

    await click(el.querySelector('[data-testid="links-Annotation-override"]'));

    expect(names(el)).toEqual(['Form a', 'Form b']);
    expect(el.querySelector('[data-testid="link-inactive"]')).toBeNull();
    expect(el.querySelector('[data-testid="links-dropped"]')?.textContent).toBe('1 inactive questionnaire was not copied.');
    expect(el.querySelector('[data-testid="link-sites"]')).toBeNull();
  });

  it('save_Override_SendsTheCopyWithoutFiltersAndOnePutPerChangedUsage', async () => {
    const root = await mount(GroupQuestionnairesTab, { groupId: 'g1' });
    await click(section(root, 'Annotation').querySelector('[data-testid="links-Annotation-override"]'));
    await click(section(root, 'FollowUp').querySelector('[data-testid="links-FollowUp-override"]'));
    await pick(root, 'FollowUp', 'c');

    await click(saveButton(root, 'gq-save'));

    expect(puts().map((c) => [c.url, c.body])).toEqual([
      ['/api/groups/g1/questionnaire-links', { version: 10, usage: 'Annotation', links: [{ questionnaireId: 'a' }, { questionnaireId: 'b' }] }],
      ['/api/groups/g1/questionnaire-links', { version: 11, usage: 'FollowUp', links: [{ questionnaireId: 'c' }] }],
    ]);
  });

  it('save_BackToInherited_SendsAnEmptyListForThatUsageAndTellsThePageTheNewVersion', async () => {
    server.own.Annotation = [link('c')];
    const emitted: unknown[][] = [];
    const root = await mount(GroupQuestionnairesTab, { groupId: 'g1' }, emitted);
    const el = section(root, 'Annotation');
    expect(el.querySelectorAll('[data-testid="link-row"]')).toHaveLength(1);

    await click(el.querySelector('[data-testid="links-Annotation-override"]'));
    expect(el.querySelectorAll('[data-testid="link-inherited"]')).toHaveLength(3);
    await click(saveButton(root, 'gq-save'));

    expect(puts().map((c) => c.body)).toEqual([{ version: 10, usage: 'Annotation', links: [] }]);
    expect(emitted).toEqual([[11]]);
  });

  it('leave_WithPendingOverride_Asks', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false);
    const root = await mount(GroupQuestionnairesTab, { groupId: 'g1' });
    await click(section(root, 'Annotation').querySelector('[data-testid="links-Annotation-override"]'));

    await router.push('/elsewhere');

    expect(confirm).toHaveBeenCalledTimes(1);
  });
});
