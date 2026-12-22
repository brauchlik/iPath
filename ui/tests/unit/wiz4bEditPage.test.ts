// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, RouterView, type Router } from 'vue-router';
import en from '../../src/locales/en.json';
import { filesChanged, livePause } from '../../src/content/liveUpdates';

// WIZ4b: the case edit page (R25a, R25b): opened from My drafts, the body site field, and the refusal of a body-site change that would switch the questionnaire.
interface Fake {
  version: number;
  title: string;
  site: string | null;
  calls: string[];
  responses: { questionnaireId: string; response: string }[];
  forms: Record<string, string[]>;
  formsFail: boolean;
  late: boolean;
  answersLand: boolean;
  reads: number;
}

const fake: Fake = { version: 5, title: 'A case', site: 'C73', calls: [], responses: [], forms: {}, formsFail: false, late: false, answersLand: false, reads: 0 };
const conflict = { ok: false, status: 409, code: 'Case.VersionConflict', errors: {} };
const ok = <T,>(data: T) => ({ ok: true, status: 200, data });
const stub = (name: string) => ({ name, render: () => null });
const passSlot = { setup: (_props: unknown, { slots }: { slots: { default?: () => unknown } }) => () => h('div', slots.default?.() as never) };

const answered = JSON.stringify({ resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [{ linkId: 'lump', answer: [{ valueString: 'firm' }] }] });
const empty = JSON.stringify({ resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [] });

const details = () => ({
  id: 'case-1', groupId: 'group-1', groupName: 'Sample group', version: fake.version, state: 'Draft', title: fake.title, subtitle: null, accessionNo: null, caseType: null,
  description: 'Text', descriptionFormat: 'Plain', blindOpinions: false, bodySiteCode: fake.site, bodySiteTitle: null, groupBlindOpinions: 'Never',
  owner: { userId: 'u1', displayName: 'Owner', city: null }, enteredOn: '2026-12-04T10:00:00Z', legacyType: null, removalReason: null, documents: [], images: [], comments: [],
  commentCount: 0, commentsHidden: false, hiddenOpinionCount: 0, canComment: false, canRevealOpinions: false, writableCommentTypes: [], commentForms: [],
  can: { edit: true, addImages: true, publish: true, unpublish: false, discard: true, changeBlindOpinions: false }, valueSets: { effectiveTopography: 'icdo-topo', effectiveMorphology: 'icdo-morpho' },
});

vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve(ok([])),
  getCase: () => {
    fake.reads++;
    return Promise.resolve(ok(details()));
  },
  getCaseNeighbours: () => Promise.resolve({ ok: false, status: 404, code: null, errors: {} }),
  recordCaseVisit: () => Promise.resolve(ok(undefined)),
  getCaseResponses: () => Promise.resolve(ok(fake.responses.map((r) => ({
    questionnaireId: r.questionnaireId, questionnaireName: 'Form', versionId: 'v1', versionNumber: 1, versionStatus: 'Active', textMode: 'Summary', templates: [],
    questionnaire: '{"item":[]}', response: r.response, savedOn: '2026-12-04T10:00:00Z',
  })))),
  getGroupForms: (_group: string, site: string) => {
    fake.calls.push(`forms:${site}`);
    if (fake.formsFail) return Promise.resolve({ ok: false, status: 500, code: 'Server.Error', errors: {} });
    return Promise.resolve(ok({ site, matchedAt: site, forms: (fake.forms[site] ?? []).map((questionnaireId) => ({ questionnaireId, name: questionnaireId })) }));
  },
  editCase: (_id: string, version: number, fields: { title: string | null }) => {
    fake.calls.push(`edit@${version}`);
    if (version !== fake.version) return Promise.resolve(conflict);
    fake.title = fields.title ?? '';
    fake.version++;
    return Promise.resolve(ok({ id: 'case-1', version: fake.version, state: 'Draft' }));
  },
  setCaseBodySite: (_id: string, version: number, code: string | null) => {
    fake.calls.push(`site@${version}:${code}`);
    if (fake.late) {
      fake.late = false;
      fake.version++; // a file landed meanwhile
    }

    if (version !== fake.version) return Promise.resolve(conflict);
    fake.site = code;
    fake.version++;
    return Promise.resolve(ok({ id: 'case-1', version: fake.version, state: 'Draft' }));
  },
  removeCaseResponse: (_id: string, questionnaireId: string, version: number) => {
    fake.calls.push(`remove@${version}:${questionnaireId}`);
    if (fake.answersLand) {
      // Another tab saves answers into that response between the check and this DELETE: the version moves on.
      fake.answersLand = false;
      fake.responses = fake.responses.map((r) => (r.questionnaireId === questionnaireId ? { ...r, response: answered } : r));
      fake.version++;
    }

    if (version !== fake.version) return Promise.resolve(conflict);
    fake.responses = fake.responses.filter((r) => r.questionnaireId !== questionnaireId);
    fake.version++;
    return Promise.resolve(ok({ id: 'case-1', version: fake.version, state: 'Draft' }));
  },
  editDocument: vi.fn(), publishCase: vi.fn(), unpublishCase: vi.fn(),
}));
vi.mock('../../src/api/valueSets', async (original) => ({
  ...(await original<Record<string, unknown>>()),
  valueSetTitles: (_set: string, _lang: string, codes: string[]) => Promise.resolve(ok(Object.fromEntries(codes.map((code) => [code, ({ C73: 'Thyroid gland', C77: 'Lymph nodes', C22: 'Liver' } as Record<string, string>)[code] ?? ''])))),
  searchValueSet: (_set: string, _lang: string, query: { q?: string }) => Promise.resolve(ok({
    items: [{ code: 'C77', title: 'Lymph nodes', pickable: true, hasChildren: false, path: ['Haematopoietic'] }, { code: 'C22', title: 'Liver', pickable: true, hasChildren: false, path: [] }]
      .filter((item) => item.title.toLowerCase().includes((query.q ?? '').toLowerCase()) || item.code === query.q?.toUpperCase()),
    total: 2,
  })),
}));
vi.mock('../../src/api/rooms', () => ({ startRoom: vi.fn() }));
vi.mock('../../src/content/useGroups', () => ({ useGroups: () => ({ activeGroupId: ref<string | null>(null), refreshCounts: () => Promise.resolve() }) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: ref(null), refresh: () => Promise.resolve() }) }));
for (const name of ['AppShell', 'CaseClinical', 'CaseDiscussion', 'CaseGallery', 'CaseTasks', 'CaseFileViewer', 'FocusView', 'ImageUploader', 'UploadLinkPanel', 'PersonName', 'ConfirmDialog']) {
  vi.doMock(`../../src/components/${name}.vue`, () => ({ default: name === 'AppShell' ? passSlot : stub(name) }));
}
vi.doMock('../../src/components/WindowBlock.vue', () => ({ default: { ...passSlot, methods: { focusHeading: () => undefined } } }));

const { default: CaseViewPage } = await import('../../src/pages/CaseViewPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
let router: Router;

async function settle() {
  for (let i = 0; i < 12; i++) {
    await Promise.resolve();
    await nextTick();
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

async function open(path = '/cases/case-1?edit=1') {
  router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: { render: () => h('p', 'home') } },
      { path: '/login', component: { render: () => h('p', 'login') } },
      { path: '/cases/:caseId', component: CaseViewPage },
      { path: '/cases/:caseId/images/:imageId', component: CaseViewPage },
      { path: '/cases/:caseId/wizard', component: { render: () => h('p', 'wizard') } },
    ],
  });
  await router.push(path);
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } });
  const app = createApp({ render: () => h(RouterView) });
  app.use(i18n).use(router).mount(root);
  mounted.push({ app, root });
  await router.isReady();
  await settle();
  return root;
}

const q = (root: HTMLElement, id: string) => root.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
const input = (root: HTMLElement) => q(root, 'body-site-input') as HTMLInputElement;

async function chooseSite(root: HTMLElement, text: string, code: string) {
  input(root).value = text;
  input(root).dispatchEvent(new Event('input'));
  await new Promise((resolve) => setTimeout(resolve, 260));
  await settle();
  const rows = Array.from(root.querySelectorAll('[data-testid="body-site-results"] li'));
  const row = rows.find((li) => li.textContent?.includes(code)) as HTMLElement;
  row.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true }));
  await settle();
}

async function mountWizardSite() {
  const root = await open();
  await chooseSite(root, 'lymph', 'C77');
  return root;
}

const save = async (root: HTMLElement) => {
  q(root, 'case-edit-save')!.click();
  await settle();
};

beforeEach(() => {
  Object.assign(fake, { version: 5, title: 'A case', site: 'C73', calls: [], responses: [], forms: {}, formsFail: false, late: false, answersLand: false, reads: 0 });
  window.matchMedia = (() => ({ matches: false, addEventListener: () => undefined, removeEventListener: () => undefined })) as never;
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

describe('the edit page opened from My drafts', () => {
  it('editQuery_OpensTheEditFormAndCleansTheAddress_WithALinkToTheWizard', async () => {
    const root = await open();

    expect(q(root, 'case-edit')).not.toBeNull();
    expect(router.currentRoute.value.query.edit).toBeUndefined();
    expect(q(root, 'edit-continue-wizard')!.getAttribute('href')).toBe('/cases/case-1/wizard');
  });

  it('withoutTheQuery_TheCasePageShowsNoEditForm_ButALinkToTheWizardForADraft', async () => {
    const root = await open('/cases/case-1');
    expect(q(root, 'case-edit')).toBeNull();
    expect(q(root, 'draft-continue-wizard')!.getAttribute('href')).toBe('/cases/case-1/wizard');
  });
});

describe('the body site field', () => {
  it('showsTheCurrentSiteByName', async () => {
    const root = await open();
    expect(input(root).value).toBe('Thyroid gland (C73)');
  });

  it('sameQuestionnaire_IsAllowed_AnswersStay', async () => {
    fake.responses = [{ questionnaireId: 'qa', response: answered }];
    fake.forms = { C77: ['qa', 'qb'] };
    const root = await open();
    await chooseSite(root, 'lymph', 'C77');

    await save(root);

    expect(fake.site).toBe('C77');
    expect(fake.responses.map((r) => r.questionnaireId)).toEqual(['qa']);
    expect(q(root, 'case-edit')).toBeNull(); // saved, back to the case page
  });

  it('otherQuestionnaireWithAnswers_IsRefused_NothingWritten', async () => {
    fake.responses = [{ questionnaireId: 'qa', response: answered }];
    fake.forms = { C77: ['qb'] };
    const root = await open();
    await chooseSite(root, 'lymph', 'C77');

    await save(root);

    expect(q(root, 'body-site-error')!.textContent).toBe('Changing the body site would change the questionnaire. This is not supported yet.');
    expect(fake.calls.filter((call) => !call.startsWith('forms'))).toEqual([]);
    expect(fake.site).toBe('C73');
    expect(fake.responses).toHaveLength(1);
    expect(q(root, 'case-edit')).not.toBeNull(); // still open, the typed site is kept
  });

  it('otherQuestionnaireWithoutAnswers_IsAllowed_TheEmptyResponseGoesWithIt', async () => {
    fake.responses = [{ questionnaireId: 'qa', response: empty }];
    fake.forms = { C77: ['qb'] };
    const root = await open();
    await chooseSite(root, 'lymph', 'C77');

    await save(root);

    expect(fake.site).toBe('C77');
    expect(fake.responses).toEqual([]);
    expect(q(root, 'body-site-error')).toBeNull();
  });

  it('answersLandBeforeTheRemoval_TheConflictNeverDeletesThem', async () => {
    fake.responses = [{ questionnaireId: 'qa', response: empty }];
    fake.forms = { C77: ['qb'] };
    fake.answersLand = true;
    const root = await mountWizardSite();
    await save(root);

    expect(fake.site).toBe('C77');
    expect(fake.calls.filter((call) => call.startsWith('remove'))).toHaveLength(1); // not repeated on the new version
    expect(fake.responses.map((r) => r.questionnaireId)).toEqual(['qa']);
    expect(fake.responses[0]!.response).toBe(answered);
    expect(q(root, 'case-edit')).toBeNull(); // the save itself went through
  });

  it('formsCannotBeAsked_WithAnswers_Refuses_WithoutAnswersAllows', async () => {
    fake.formsFail = true;
    fake.responses = [{ questionnaireId: 'qa', response: answered }];
    const withAnswers = await open();
    await chooseSite(withAnswers, 'lymph', 'C77');
    await save(withAnswers);
    expect(q(withAnswers, 'body-site-error')!.textContent).toContain('could not be checked');
    expect(fake.site).toBe('C73');

    fake.responses = [];
    const without = await open();
    await chooseSite(without, 'lymph', 'C77');
    await save(without);
    expect(fake.site).toBe('C77');
  });

  it('onlyTheSiteChanged_WritesTheSiteAlone_OnTheNewVersionAfterALateUpload', async () => {
    fake.late = true;
    const root = await open();
    await chooseSite(root, 'liver', 'C22');

    await save(root);

    expect(fake.calls.filter((call) => !call.startsWith('forms'))).toEqual(['site@5:C22', 'site@6:C22']);
    expect(fake.site).toBe('C22');
    expect(fake.title).toBe('A case');
  });

  it('titleAndSiteChanged_TwoWritesEachOnTheVersionTheLastReturned', async () => {
    const root = await open();
    const title = root.querySelector('#edit-title') as HTMLInputElement;
    title.value = 'Renamed';
    title.dispatchEvent(new Event('input'));
    await chooseSite(root, 'liver', 'C22');

    await save(root);

    expect(fake.calls.filter((call) => !call.startsWith('forms'))).toEqual(['edit@5', 'site@6:C22']);
    expect(fake.title).toBe('Renamed');
    expect(fake.site).toBe('C22');
  });
});

// UPLOAD2: a file event while the edit form is open must not replace the version the form saves against: a save after someone else's change still meets the conflict (WIZFIX1) instead of overwriting it.
describe('files changed while the edit form is open', () => {
  it('liveFilesEvent_WhileEditing_DoesNotReadTheCase_SoTheSaveStillMeetsTheConflict', async () => {
    const root = await open();
    const reads = fake.reads;
    const title = root.querySelector('#edit-title') as HTMLInputElement;
    title.value = 'Mine';
    title.dispatchEvent(new Event('input'));
    fake.version = 6; // someone else saved a new title meanwhile
    fake.title = 'Theirs';

    filesChanged.value = { seq: Date.now(), caseId: 'case-1' };
    await new Promise((resolve) => setTimeout(resolve, livePause + 100));
    await settle();
    expect(fake.reads).toBe(reads);

    await save(root);

    expect(fake.calls.filter((call) => !call.startsWith('forms'))).toEqual(['edit@5']);
    expect(fake.title).toBe('Theirs');
  });
});
