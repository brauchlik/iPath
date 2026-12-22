// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, onMounted, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, RouterView } from 'vue-router';
import en from '../../src/locales/en.json';
/* eslint-disable vue/one-component-per-file -- test stubs and a tiny host component */

// EDITQ1 (review round 1): the case page's edit mode with a questionnaire, at the level of the page and of the form component. The API is a small fake
// server (version counted by every write, a write on another version answers 409), LHC-Forms is a stub whose content the test sets.
interface Fake {
  version: number;
  title: string;
  site: string | null;
  calls: string[];
  responses: { questionnaireId: string; response: string }[];
  forms: Record<string, string[]>;
  formsFail: string[];
  afterEdit: (() => void) | null;
}

const fake: Fake = { version: 5, title: 'A case', site: 'C73', calls: [], responses: [], forms: {}, formsFail: [], afterEdit: null };
const lhc = { current: null as unknown, forceEmpty: false, fail: false };
const conflict = { ok: false, status: 409, code: 'Case.VersionConflict', errors: {} };
const ok = <T,>(data: T) => ({ ok: true, status: 200, data });
const stub = (name: string) => ({ name, render: () => null });
const passSlot = { setup: (_props: unknown, { slots }: { slots: { default?: () => unknown } }) => () => h('div', slots.default?.() as never) };

const response = (answer?: string) => JSON.stringify({ resourceType: 'QuestionnaireResponse', status: 'in-progress', item: answer ? [{ linkId: 'lump', answer: [{ valueString: answer }] }] : [] });
const form = '{"resourceType":"Questionnaire","status":"active","item":[{"linkId":"lump","text":"Lump","type":"string"}]}';
const version = () => ({ id: 'case-1', version: fake.version, state: 'Published' });

const details = () => ({
  id: 'case-1', groupId: 'group-1', groupName: 'Sample group', version: fake.version, state: 'Published', title: fake.title, subtitle: null, accessionNo: null, caseType: null,
  description: 'Text', descriptionFormat: 'Plain', blindOpinions: false, bodySiteCode: fake.site, bodySiteTitle: null, groupBlindOpinions: 'Never',
  owner: { userId: 'u1', displayName: 'Owner', city: null }, enteredOn: '2026-12-04T10:00:00Z', legacyType: null, removalReason: null, documents: [], images: [], comments: [],
  commentCount: 0, commentsHidden: false, hiddenOpinionCount: 0, canComment: false, canRevealOpinions: false, writableCommentTypes: [], commentForms: [],
  can: { edit: true, addImages: true, publish: true, unpublish: true, discard: true, changeBlindOpinions: false }, valueSets: { effectiveTopography: 'icdo-topo', effectiveMorphology: 'icdo-morpho' },
});

vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getCase: () => Promise.resolve(ok(details())),
  getCaseNeighbours: () => Promise.resolve({ ok: false, status: 404, code: null, errors: {} }),
  recordCaseVisit: () => Promise.resolve(ok(undefined)),
  getCaseResponses: () => Promise.resolve(ok(fake.responses.map((r) => ({
    questionnaireId: r.questionnaireId, questionnaireName: `Stored ${r.questionnaireId}`, versionId: 'v1', versionNumber: 1, versionStatus: 'Active', textMode: 'Summary', templates: [],
    questionnaire: form, response: r.response, savedOn: '2026-12-04T10:00:00Z',
  })))),
  getGroupForms: (_group: string, site: string) => {
    fake.calls.push(`forms:${site}`);
    if (fake.formsFail.includes(site)) return Promise.resolve({ ok: false, status: 500, code: 'Server.Error', errors: {} });
    return Promise.resolve(ok({ site, matchedAt: site, forms: (fake.forms[site] ?? []).map((questionnaireId) => ({ questionnaireId, name: `Offered ${questionnaireId}`, versionId: 'v1', versionNumber: 1, textMode: 'Summary', templates: [], questionnaire: form })) }));
  },
  editCase: (_id: string, at: number, fields: { title: string | null }) => {
    fake.calls.push(`edit@${at}`);
    if (at !== fake.version) return Promise.resolve(conflict);
    fake.title = fields.title ?? '';
    fake.version++;
    const answer = ok(version());
    fake.afterEdit?.();
    return Promise.resolve(answer);
  },
  setCaseBodySite: (_id: string, at: number, code: string | null) => {
    fake.calls.push(`site@${at}:${code}`);
    if (at !== fake.version) return Promise.resolve(conflict);
    fake.site = code;
    fake.version++;
    return Promise.resolve(ok(version()));
  },
  saveCaseResponse: (_id: string, questionnaireId: string, at: number, _versionId: string, response: unknown) => {
    fake.calls.push(`save@${at}:${questionnaireId}`);
    if (at !== fake.version) return Promise.resolve(conflict);
    const text = JSON.stringify(response);
    fake.responses = fake.responses.some((r) => r.questionnaireId === questionnaireId)
      ? fake.responses.map((r) => (r.questionnaireId === questionnaireId ? { ...r, response: text } : r))
      : [...fake.responses, { questionnaireId, response: text }];
    fake.version++;
    return Promise.resolve(ok(version()));
  },
  removeCaseResponse: (_id: string, questionnaireId: string, at: number) => {
    fake.calls.push(`remove@${at}:${questionnaireId}`);
    if (at !== fake.version) return Promise.resolve(conflict);
    fake.responses = fake.responses.filter((r) => r.questionnaireId !== questionnaireId);
    fake.version++;
    return Promise.resolve(ok(version()));
  },
  editDocument: vi.fn(), publishCase: vi.fn(), unpublishCase: vi.fn(),
}));
vi.mock('../../src/api/valueSets', async (original) => ({
  ...(await original<Record<string, unknown>>()),
  valueSetTitles: (_set: string, _lang: string, codes: string[]) => Promise.resolve(ok(Object.fromEntries(codes.map((code) => [code, ''])))),
  searchValueSet: () => Promise.resolve(ok({ items: [], total: 0 })),
}));
vi.mock('../../src/api/rooms', () => ({ startRoom: vi.fn() }));
vi.mock('../../src/content/useGroups', () => ({ useGroups: () => ({ activeGroupId: ref<string | null>(null), refreshCounts: () => Promise.resolve() }) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: ref(null), refresh: () => Promise.resolve() }) }));
for (const name of ['AppShell', 'CaseClinical', 'CaseDiscussion', 'CaseGallery', 'CaseTasks', 'CaseFileViewer', 'FocusView', 'ImageUploader', 'UploadLinkPanel', 'PersonName', 'ConfirmDialog']) {
  vi.doMock(`../../src/components/${name}.vue`, () => ({ default: name === 'AppShell' ? passSlot : stub(name) }));
}
vi.doMock('../../src/components/WindowBlock.vue', () => ({ default: { ...passSlot, methods: { focusHeading: () => undefined } } }));
// LHC-Forms: draws at once; what it "holds" is lhc.current (else the answers it was given; forceEmpty: the merge failed and it shows nothing).
vi.doMock('../../src/components/LhcForm.vue', () => ({
  default: defineComponent({
    props: { questionnaire: { type: Object, default: null }, answers: { type: Object, default: null }, testid: { type: String, default: '' } },
    emits: ['ready', 'failed'],
    setup(props, { emit, expose }) {
      onMounted(() => {
        lhc.current = null;
        // fail: LHC-Forms could not draw the form at all (LhcForm is in its error state: no ready, only failed).
        emit(lhc.fail ? 'failed' : 'ready');
      });
      expose({ response: () => (lhc.forceEmpty ? JSON.parse(response()) : (lhc.current ?? props.answers ?? JSON.parse(response()))) });
      return () => h('div', { 'data-testid': props.testid });
    },
  }),
}));

const { default: CaseViewPage } = await import('../../src/pages/CaseViewPage.vue');
const { default: CaseEditForm } = await import('../../src/components/CaseEditForm.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } });
const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

async function settle() {
  for (let i = 0; i < 12; i++) {
    await Promise.resolve();
    await nextTick();
    await wait(0);
  }
}

async function open() {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/', component: { render: () => h('p', 'home') } }, { path: '/login', component: { render: () => h('p', 'login') } }, { path: '/cases/:caseId', component: CaseViewPage }],
  });
  await router.push('/cases/case-1?edit=1');
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(RouterView) });
  app.use(i18n()).use(router).mount(root);
  mounted.push({ app, root });
  await router.isReady();
  await settle();
  return root;
}

const q = (root: HTMLElement, id: string) => root.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
const writes = () => fake.calls.filter((call) => !call.startsWith('forms'));

// The person types in the form: what it holds changes, LHC-Forms gives no event, the DOM's input event is what the editor listens to.
async function type(root: HTMLElement, answer: string) {
  lhc.current = JSON.parse(response(answer));
  q(root, 'edit-lhc')!.dispatchEvent(new Event('input', { bubbles: true }));
  await wait(300);
  await settle();
}

async function save(root: HTMLElement) {
  q(root, 'case-edit-save')!.click();
  await settle();
}

beforeEach(() => {
  Object.assign(fake, { version: 5, title: 'A case', site: 'C73', calls: [], responses: [{ questionnaireId: 'qa', response: response('firm') }], forms: { C73: ['qa'] }, formsFail: [], afterEdit: null });
  Object.assign(lhc, { current: null, forceEmpty: false, fail: false });
  window.matchMedia = (() => ({ matches: false, addEventListener: () => undefined, removeEventListener: () => undefined })) as never;
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

describe('Save writes the answers on the version the editor holds', () => {
  it('answersOnlyChanged_OneWriteOnTheHeldVersion_SummaryAndEditorClose', async () => {
    const root = await open();
    await type(root, 'soft');

    await save(root);

    expect(writes()).toEqual(['save@5:qa']);
    expect(fake.responses[0]!.response).toBe(response('soft'));
    expect(q(root, 'case-edit')).toBeNull();
  });

  it('theSavedAnswersAreTheOnesTyped_AnUnchangedFormWritesNothing', async () => {
    const root = await open();
    await save(root);
    expect(writes()).toEqual(['edit@5']); // the case fields as before; no answer written
    expect(fake.responses[0]!.response).toBe(response('firm'));
  });

  it('somebodyElseSavedAnswersMeanwhile_Conflict_NothingOverwritten_EditorStaysOpen', async () => {
    const root = await open();
    await type(root, 'soft');
    fake.version = 6; // somebody else saved other answers on the same case
    fake.responses = [{ questionnaireId: 'qa', response: response('theirs') }];

    await save(root);

    expect(writes()).toEqual(['save@5:qa']); // the held version, not a freshly read one, and no repeat
    expect(fake.responses[0]!.response).toBe(response('theirs'));
    expect(q(root, 'case-edit-reload')).not.toBeNull();
    expect(q(root, 'case-edit')).not.toBeNull();
  });

  it('somebodyElseChangedTheTitleMeanwhile_Conflict_NotRepeated', async () => {
    const root = await open();
    await type(root, 'soft');
    fake.version = 6;
    fake.title = 'Theirs';

    await save(root);

    expect(writes()).toEqual(['save@5:qa']);
    expect(fake.responses[0]!.response).toBe(response('firm'));
    expect(q(root, 'case-edit-reload')).not.toBeNull();
  });

  it('onlyFilesChangedMeanwhile_ConflictIsRepeatedOnceOnTheNewVersion', async () => {
    const root = await open();
    await type(root, 'soft');
    fake.version = 6; // an upload counted the version up

    await save(root);

    expect(writes()).toEqual(['save@5:qa', 'save@6:qa']);
    expect(fake.responses[0]!.response).toBe(response('soft'));
    expect(q(root, 'case-edit')).toBeNull();
  });

  it('titleAndAnswers_TwoWritesEachOnTheVersionTheLastReturned', async () => {
    const root = await open();
    const title = root.querySelector('#edit-title') as HTMLInputElement;
    title.value = 'Renamed';
    title.dispatchEvent(new Event('input'));
    await type(root, 'soft');

    await save(root);

    expect(writes()).toEqual(['edit@5', 'save@6:qa']);
    expect(fake.title).toBe('Renamed');
    expect(fake.responses[0]!.response).toBe(response('soft'));
  });

  it('titleWrittenThenSomebodyElseSaves_AnswersConflict_SaysTheFieldsWereSaved', async () => {
    const root = await open();
    const title = root.querySelector('#edit-title') as HTMLInputElement;
    title.value = 'Renamed';
    title.dispatchEvent(new Event('input'));
    await type(root, 'soft');
    fake.afterEdit = () => {
      fake.version++; // somebody else's change lands between the two writes
      fake.responses = [{ questionnaireId: 'qa', response: response('theirs') }];
    };

    await save(root);

    expect(writes()).toEqual(['edit@5', 'save@6:qa']);
    expect(fake.responses[0]!.response).toBe(response('theirs'));
    expect(q(root, 'case-edit-message')!.textContent).toContain('case fields were saved');
    expect(q(root, 'case-edit-reload')).not.toBeNull();
  });

  it('allAnswersClearedOnAStoredForm_IsRemoved', async () => {
    const root = await open();
    await type(root, '');
    await save(root);
    expect(writes()).toEqual(['remove@5:qa']);
    expect(fake.responses).toEqual([]);
  });
});

// The form component on its own.
async function mountForm(site: string | null = 'C73') {
  const props = ref({ site, busy: false, readOnly: false });
  const handle = ref<InstanceType<typeof CaseEditForm> | null>(null);
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(CaseEditForm, { ref: handle, caseId: 'case-1', groupId: 'group-1', ...props.value }) });
  app.use(i18n()).mount(root);
  mounted.push({ app, root });
  await settle();
  return { root, props, handle };
}

describe('the questionnaire form of the edit mode', () => {
  it('failedFormsRequestAfterASiteChange_KeepsTheFormsAndTheTypedAnswers', async () => {
    fake.responses = [];
    const { root, props, handle } = await mountForm('C73');
    await type(root, 'soft');
    fake.formsFail = ['C77'];

    props.value = { ...props.value, site: 'C77' };
    await settle();
    const plan = handle.value!.plan();

    expect(plan.writes.map((w) => [w.kind, w.questionnaireId])).toEqual([['save', 'qa']]);
    expect(plan.dropped).toEqual([]);
    expect(q(root, 'edit-form')).not.toBeNull();
  });

  it('newSiteWithoutTheFormTypedIn_IsReportedAsDropped_NotWrittenSilently', async () => {
    fake.responses = [];
    fake.forms = { C73: ['qa'], C77: ['qb'] };
    const { root, props, handle } = await mountForm('C73');
    await type(root, 'soft');

    props.value = { ...props.value, site: 'C77' };
    await settle();
    const plan = handle.value!.plan();

    expect(plan.dropped).toEqual(['qa']);
    expect(plan.writes).toEqual([]);
  });

  it('afterTheWrite_UnchangedIsWhatWasWritten_NotWhatWasTypedMeanwhile', async () => {
    const { root, handle } = await mountForm();
    await type(root, 'soft');
    const { writes: planned } = handle.value!.plan();
    expect(planned).toHaveLength(1);

    await type(root, 'softer'); // typed while the writes were under way
    await handle.value!.written(planned);

    expect(handle.value!.dirty).toBe(true);
    expect(handle.value!.plan().writes.map((w) => (w.kind === 'save' ? JSON.stringify(w.response) : ''))).toEqual([JSON.stringify(JSON.parse(response('softer')))]);
  });

  it('afterTheWrite_NothingTypedMeanwhile_IsClean', async () => {
    const { root, handle } = await mountForm();
    await type(root, 'soft');
    await handle.value!.written(handle.value!.plan().writes);
    expect(handle.value!.dirty).toBe(false);
  });

  it('storedAnswersTheFormCouldNotTakeIn_ReadOnlyWithANote_NeverWritten', async () => {
    lhc.forceEmpty = true; // the merge failed: the form shows nothing although the case has answers
    const { root, handle } = await mountForm();

    expect(q(root, 'edit-form-locked')).not.toBeNull();
    expect(root.querySelector('fieldset')!.disabled).toBe(true);
    lhc.forceEmpty = false;
    await type(root, 'one answer');
    expect(handle.value!.plan().writes).toEqual([]);
    expect(handle.value!.dirty).toBe(false);
  });

  it('formCouldNotBeDrawnAtAll_ReadOnlyWithANote_SaveWritesNothing', async () => {
    lhc.fail = true; // LhcForm is in its error state: it never says ready, so no baseline is taken
    const { root, handle } = await mountForm();

    expect(q(root, 'edit-form-locked')).not.toBeNull();
    expect(root.querySelector('fieldset')!.disabled).toBe(true);
    await type(root, 'one answer');
    expect(handle.value!.plan().writes).toEqual([]);
    expect(handle.value!.dirty).toBe(false);
    expect(fake.responses).toEqual([{ questionnaireId: 'qa', response: response('firm') }]);
  });

  it('formCouldNotBeDrawn_NoStoredAnswers_NothingToProtect_NoNote', async () => {
    lhc.fail = true;
    fake.responses = [];
    const { root, handle } = await mountForm();

    expect(q(root, 'edit-form-locked')).toBeNull();
    expect(handle.value!.plan().writes).toEqual([]);
  });

  it('whileSaving_TheFormHoldsStill', async () => {
    const { root, props } = await mountForm();
    expect(root.querySelector('fieldset')!.disabled).toBe(false);
    props.value = { ...props.value, busy: true };
    await settle();
    expect(root.querySelector('fieldset')!.disabled).toBe(true);
  });
});
