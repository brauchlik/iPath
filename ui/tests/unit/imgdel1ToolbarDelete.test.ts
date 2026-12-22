// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, RouterView } from 'vue-router';
import en from '../../src/locales/en.json';

// IMGDEL1: the toolbar's "Delete image" on the case page: asks first, removes the open file, then shows the next one (the one before for the last; the case for the only one).
const ok = <T,>(data: T) => ({ ok: true, status: 200, data });
const png = (id: string) => ({ id, originalFileName: `${id}.png`, kind: 'Image', thumbnails: null });
const node = (id: string) => ({ id, kind: 'Image', title: null, description: null, stain: null, magnification: null, children: [], image: png(id), file: null });
let ids = ['a', 'b', 'c'];
let can = { edit: true };
const removeCaseImage = vi.fn((_caseId: string, id: string) => {
  ids = ids.filter((other) => other !== id);
  return Promise.resolve({ ok: true, status: 204, data: undefined });
});
const details = () => ({
  id: 'case-1', groupId: 'group-1', groupName: 'Sample group', version: 5, state: 'Published', title: 'A case', subtitle: null, accessionNo: null, caseType: null,
  description: 'Text', descriptionFormat: 'Plain', blindOpinions: false, bodySiteCode: null, bodySiteTitle: null, groupBlindOpinions: 'Never',
  owner: { userId: 'u1', displayName: 'Owner', city: null }, enteredOn: '2026-12-04T10:00:00Z', legacyType: null, removalReason: null, documents: ids.map(node), images: ids.map(png), comments: [],
  commentCount: 0, commentsHidden: false, hiddenOpinionCount: 0, canComment: false, canRevealOpinions: false, writableCommentTypes: [], commentForms: [],
  can: { edit: can.edit, addImages: can.edit, publish: false, unpublish: false, discard: false, changeBlindOpinions: false }, valueSets: { effectiveTopography: 'icdo-topo', effectiveMorphology: 'icdo-morpho' },
});

vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getCase: () => Promise.resolve(ok(details())),
  getCaseNeighbours: () => Promise.resolve({ ok: false, status: 404, code: null, errors: {} }),
  recordCaseVisit: () => Promise.resolve(ok(undefined)),
  getCaseResponses: () => Promise.resolve(ok([])),
  removeCaseImage: (...args: [string, string]) => removeCaseImage(...args),
  editCase: vi.fn(), editDocument: vi.fn(), publishCase: vi.fn(), unpublishCase: vi.fn(), removeCaseResponse: vi.fn(), saveCaseResponse: vi.fn(), setCaseBodySite: vi.fn(),
}));
vi.mock('../../src/api/rooms', () => ({ startRoom: vi.fn() }));
vi.mock('../../src/content/useGroups', () => ({ useGroups: () => ({ activeGroupId: ref<string | null>(null), refreshCounts: () => Promise.resolve() }) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: ref(null), refresh: () => Promise.resolve() }) }));
const stub = (name: string) => ({ name, render: () => null });
for (const name of ['CaseClinical', 'CaseDiscussion', 'CaseGallery', 'CaseTasks', 'CaseFileViewer', 'FocusView', 'ImageUploader', 'UploadLinkPanel', 'PersonName']) {
  vi.doMock(`../../src/components/${name}.vue`, () => ({ default: stub(name) }));
}
vi.doMock('../../src/components/AppShell.vue', () => ({ default: { render() { return h('div', (this as unknown as { $slots: { default?: () => unknown } }).$slots.default?.() as never); } } }));
// The toolbar as plain buttons; the dialog as its two buttons.
vi.doMock('../../src/components/WindowBlock.vue', () => ({
  default: {
    props: ['actions'],
    methods: { focusHeading: () => undefined },
    render() {
      const actions = (this as unknown as { actions: { id: string; run: () => void }[] }).actions;
      return h('div', actions.map((a) => h('button', { 'data-action': a.id, onClick: a.run })));
    },
  },
}));
vi.doMock('../../src/components/ConfirmDialog.vue', () => ({
  default: { emits: ['confirm', 'cancel'], render() { const self = this as unknown as { $emit: (e: string) => void }; return h('div', [h('button', { 'data-testid': 'confirm-ok', onClick: () => self.$emit('confirm') }), h('button', { 'data-testid': 'confirm-cancel', onClick: () => self.$emit('cancel') })]); } },
}));

const { default: CaseViewPage } = await import('../../src/pages/CaseViewPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
async function settle() {
  for (let i = 0; i < 12; i++) {
    await Promise.resolve();
    await nextTick();
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

async function open(path: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: { render: () => h('p', 'home') } },
      { path: '/login', component: { render: () => h('p', 'login') } },
      { path: '/cases/:caseId', component: CaseViewPage },
      { path: '/cases/:caseId/images/:imageId', component: CaseViewPage },
    ],
  });
  await router.push(path);
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(RouterView) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } })).use(router).mount(root);
  mounted.push({ app, root });
  await router.isReady();
  await settle();
  return { router, root };
}
const button = (root: HTMLElement, selector: string) => root.querySelector<HTMLElement>(selector);

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  ids = ['a', 'b', 'c'];
  can = { edit: true };
  removeCaseImage.mockClear();
});

describe('IMGDEL1: Delete image in the case toolbar', () => {
  it('open_Confirm_RemovesTheFileAndShowsTheNextOne', async () => {
    const { router, root } = await open('/cases/case-1/images/b');
    button(root, '[data-action="deleteImage"]')!.click();
    await settle();
    expect(removeCaseImage).not.toHaveBeenCalled();
    button(root, '[data-testid="confirm-ok"]')!.click();
    await settle();
    expect(removeCaseImage).toHaveBeenCalledExactlyOnceWith('case-1', 'b');
    expect(router.currentRoute.value.path).toBe('/cases/case-1/images/c');
  });

  it('open_Cancel_RemovesNothing', async () => {
    const { router, root } = await open('/cases/case-1/images/b');
    button(root, '[data-action="deleteImage"]')!.click();
    await settle();
    button(root, '[data-testid="confirm-cancel"]')!.click();
    await settle();
    expect(removeCaseImage).not.toHaveBeenCalled();
    expect(router.currentRoute.value.path).toBe('/cases/case-1/images/b');
  });

  it('lastFile_ShowsThePreviousOne_AndTheOnlyFileLeavesToTheCase', async () => {
    ids = ['a', 'b'];
    const { router, root } = await open('/cases/case-1/images/b');
    button(root, '[data-action="deleteImage"]')!.click();
    await settle();
    button(root, '[data-testid="confirm-ok"]')!.click();
    await settle();
    expect(router.currentRoute.value.path).toBe('/cases/case-1/images/a');
    button(root, '[data-action="deleteImage"]')!.click();
    await settle();
    button(root, '[data-testid="confirm-ok"]')!.click();
    await settle();
    expect(router.currentRoute.value.path).toBe('/cases/case-1');
  });

  it('personWhoMayNotEdit_SeesNoButton', async () => {
    can = { edit: false };
    const { root } = await open('/cases/case-1/images/b');
    expect(button(root, '[data-action="deleteImage"]')).toBeNull();
  });

  it('caseLevel_NoFileOpen_NoButton', async () => {
    const { root } = await open('/cases/case-1');
    expect(button(root, '[data-action="deleteImage"]')).toBeNull();
  });
});
