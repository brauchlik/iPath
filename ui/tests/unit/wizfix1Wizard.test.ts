// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, type Router } from 'vue-router';
import en from '../../src/locales/en.json';

// WIZFIX1: the case wizard against a small fake server that keeps the case's version the way the real one does (every write counts, a write on
// another version answers 409 Case.VersionConflict, a refused publish changes nothing). The paths of the maintainer's note R24 and the true conflict.
interface Fake {
  version: number;
  title: string;
  accessionNo: string;
  state: string;
  images: number;
  calls: string[];
  failEditsWith: { status: number; code: string } | null;
  holdUploads: boolean;
  landing: (() => void)[];
}

const fake: Fake = { version: 0, title: '', accessionNo: '', state: 'Draft', images: 0, calls: [], failEditsWith: null, holdUploads: false, landing: [] };
const conflict = { ok: false, status: 409, code: 'Case.VersionConflict', errors: {} };
const ok = <T,>(data: T) => ({ ok: true, status: 200, data });
const view = () => ({ id: 'case-1', version: fake.version, state: fake.state });

vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve(ok([])),
  startCase: (_g: string, fields: { title: string | null; accessionNo: string | null }) => {
    fake.calls.push('start');
    fake.version = 1;
    fake.title = (fields.title ?? '').normalize('NFC');
    fake.accessionNo = fields.accessionNo ?? '';
    return Promise.resolve(ok(view()));
  },
  editCase: (_id: string, version: number, fields: { title: string | null; accessionNo: string | null }) => {
    fake.calls.push(`edit@${version}`);
    if (fake.failEditsWith) return Promise.resolve({ ...conflict, ...fake.failEditsWith });
    if (version !== fake.version) return Promise.resolve(conflict);
    fake.title = (fields.title ?? '').normalize('NFC');
    fake.accessionNo = fields.accessionNo ?? '';
    fake.version++;
    return Promise.resolve(ok(view()));
  },
  setCaseBodySite: (_id: string, version: number) => {
    fake.calls.push(`site@${version}`);
    if (version !== fake.version) return Promise.resolve(conflict);
    fake.version++;
    return Promise.resolve(ok(view()));
  },
  publishCase: (_id: string, version: number) => {
    fake.calls.push(`publish@${version}`);
    if (version !== fake.version) return Promise.resolve(conflict);
    if (!fake.title) return Promise.resolve({ ok: false, status: 400, code: 'Case.ContentRequired', errors: {} });
    fake.version++;
    fake.state = 'Published';
    return Promise.resolve(ok(view()));
  },
  getCase: () => Promise.resolve(ok({ ...view(), title: fake.title, subtitle: null, accessionNo: fake.accessionNo || null, caseType: null, description: null, blindOpinions: false, bodySiteCode: null, documents: [] })),
  uploadCaseImage: () => {
    fake.calls.push('upload');
    const land = () => {
      fake.version++;
      fake.images++;
      return ok({ id: `img-${fake.images}`, kind: 'Image', originalFileName: `p${fake.images}.png` });
    };
    if (!fake.holdUploads) return Promise.resolve(land());
    return new Promise((resolve) => fake.landing.push(() => resolve(land())));
  },
  getCaseResponses: () => Promise.resolve(ok([])),
  getGroupForms: () => Promise.resolve(ok({ site: null, matchedAt: null, forms: [] })),
  saveCaseResponse: vi.fn(), removeCaseResponse: vi.fn(), requestCaseAssist: vi.fn(),
  discardCase: () => Promise.resolve(ok(undefined)),
  createCaseFolder: vi.fn(), removeCaseFolder: vi.fn(), removeCaseImage: vi.fn(), removeCaseImageOnLeave: vi.fn(),
  reorderCaseImages: () => Promise.resolve(ok(undefined)),
}));
vi.mock('../../src/api/valueSets', async (original) => {
  const none = () => Promise.resolve({ ok: false, status: 404, code: null, errors: {} });
  return { ...(await original<Record<string, unknown>>()), valueSetTitles: none, searchValueSet: none };
});

const { default: CaseWizard } = await import('../../src/components/CaseWizard.vue');

const group = {
  id: 'group-1', name: 'Sample group', blindOpinions: 'Never', caseTemplate: null, caseTypes: [], hasGeneralForm: false,
  valueSets: undefined, caseAssist: false,
};

const mounted: { app: App; root: HTMLElement }[] = [];
let router: Router;

async function settle() {
  for (let i = 0; i < 12; i++) {
    await Promise.resolve();
    await nextTick();
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

async function mountWizard(draft: unknown = null) {
  router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: { render: () => h('p', 'home') } },
      { path: '/groups/:groupId', component: { render: () => h('p', 'group') } },
      { path: '/groups/:groupId/new', component: { render: () => h('p', 'new') } },
      { path: '/cases/:caseId/wizard', component: { render: () => h('p', 'wizard') } },
      { path: '/cases/:caseId', component: { render: () => h('p', 'case') } },
    ],
  });
  await router.push('/groups/group-1/new');
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } });
  const app = createApp({ render: () => h(CaseWizard, { group: group as never, draft: draft as never, onCreated: (id: string) => { void router.replace(`/cases/${id}/wizard`); } }) });
  app.use(i18n).use(router).mount(root);
  mounted.push({ app, root });
  await settle();
  return root;
}

const click = async (root: HTMLElement, testid: string) => {
  (root.querySelector(`[data-testid="${testid}"]`) as HTMLElement).click();
  await settle();
};

const typeTitle = async (root: HTMLElement, text: string) => {
  // WIZ4b: on the last page the title is asked in the header, else on page 1.
  const input = (root.querySelector('#wz-header-title') ?? root.querySelector('#wz-title')) as HTMLInputElement;
  input.value = text;
  input.dispatchEvent(new Event('input'));
  await settle();
};

async function upload(root: HTMLElement, names: string[]) {
  const input = root.querySelector('[data-testid="photos-input"]') as HTMLInputElement;
  Object.defineProperty(input, 'files', { value: names.map((name) => new File(['x'], name, { type: 'image/png' })), configurable: true });
  input.dispatchEvent(new Event('change'));
  await settle();
}

const alerts = (root: HTMLElement) => Array.from(root.querySelectorAll('[role="alert"]')).map((node) => node.textContent ?? '');

beforeEach(() => {
  Object.assign(fake, { version: 0, title: '', accessionNo: '', state: 'Draft', images: 0, calls: [], failEditsWith: null, holdUploads: false, landing: [] });
  window.matchMedia = (() => ({ matches: false, addEventListener: () => undefined, removeEventListener: () => undefined })) as never;
  globalThis.URL.createObjectURL = () => 'blob:fake';
  globalThis.URL.revokeObjectURL = () => undefined;
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

describe('title-less upload (R24)', () => {
  // The upload was still on its way when Publish was pressed: the title is asked for at the field (WIZ4b: no redirect, nothing is written), then the file
  // lands and counts the version up. The title save, which Publish carries, must go on the new version.
  it('uploadLandsAfterThePublishRefusal_TitleSavesOnTheNewVersion', async () => {
    const root = await mountWizard();
    await click(root, 'wizard-next');
    await click(root, 'wizard-next');
    fake.holdUploads = true;
    await upload(root, ['a.png']);
    await click(root, 'wizard-publish');
    expect(root.querySelector('[data-testid="header-title-error"]')).not.toBeNull();
    fake.landing.splice(0).forEach((land) => land());
    await settle();

    await typeTitle(root, 'Synthetic case');
    await click(root, 'wizard-publish');

    expect(alerts(root).join()).not.toContain('Someone else');
    expect(fake.title).toBe('Synthetic case');
    expect(fake.state).toBe('Published');
  });

  it('uploadThenPublishRefusedThenTitle_SavesOnTheCurrentVersion', async () => {
    const root = await mountWizard();
    await click(root, 'wizard-next'); // page 1 left with nothing typed: the draft is created
    await click(root, 'wizard-next'); // page 2 skipped
    await upload(root, ['a.png', 'b.png']);
    await click(root, 'wizard-publish');
    expect(root.querySelector('[data-testid="header-title-error"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="wizard-case"]')).toBeNull(); // not sent back to page 1

    await typeTitle(root, 'Synthetic case');
    await click(root, 'wizard-publish');

    expect(alerts(root).join()).not.toContain('Someone else');
    expect(fake.title).toBe('Synthetic case');
    expect(fake.state).toBe('Published');
  });
});

const back = async (root: HTMLElement) => {
  (root.querySelector('.wz-foot button') as HTMLElement).click();
  await settle();
};

const typeText = async (root: HTMLElement, text: string) => {
  const area = root.querySelector('[data-testid="wizard-text"]') as HTMLTextAreaElement;
  area.value = text;
  area.dispatchEvent(new Event('input'));
  await settle();
};

const value = (root: HTMLElement, selector: string) => (root.querySelector(selector) as HTMLInputElement).value;

describe('a true conflict', () => {
  it('anotherChangeInBetween_ShowsTheBannerKeepsTheTextAndReloadTakesTheNewVersion', async () => {
    const root = await mountWizard();
    await click(root, 'wizard-next'); // the draft exists (version 1), page 2
    await back(root);
    // Somebody else (another tab, another account that may edit) changes the title meanwhile.
    fake.title = 'Their title';
    fake.version++;

    await typeTitle(root, 'My title');
    await typeText(root, 'My own text');
    await click(root, 'wizard-next');

    expect(alerts(root).join()).toContain('Someone else changed this case');
    expect(fake.title).toBe('Their title');
    expect(value(root, '#wz-title')).toBe('My title');

    await click(root, 'wizard-reload');

    expect(alerts(root).join()).not.toContain('Someone else');
    expect(value(root, '#wz-title')).toBe('My title');
    expect((root.querySelector('[data-testid="wizard-text"]') as HTMLTextAreaElement).value).toBe('My own text');

    await click(root, 'wizard-next');

    expect(fake.title).toBe('My title');
    expect(alerts(root)).toEqual([]);
  });

  it('nextPressedTwice_NeverOverwritesTheOtherPersonsChange', async () => {
    const root = await mountWizard();
    await click(root, 'wizard-next');
    await back(root);
    fake.title = 'Their title';
    fake.version++;
    await typeTitle(root, 'My title');

    await click(root, 'wizard-next');
    await click(root, 'wizard-next');

    expect(alerts(root).join()).toContain('Someone else changed this case');
    expect(fake.title).toBe('Their title');
  });

  it('publishPressedTwice_NeverPublishesOverTheOtherPersonsChange', async () => {
    const root = await mountWizard();
    await typeTitle(root, 'My title');
    await click(root, 'wizard-next');
    await click(root, 'wizard-next');
    fake.title = 'Their title';
    fake.version++;

    await click(root, 'wizard-publish');
    await click(root, 'wizard-publish');

    expect(alerts(root).join()).toContain('Someone else changed this case');
    expect(fake.state).toBe('Draft');
    await click(root, 'wizard-reload');
    await click(root, 'wizard-publish');
    expect(fake.state).toBe('Published');
  });

  it('reload_FieldsTheUserDidNotTouchShowTheServersValues', async () => {
    const root = await mountWizard();
    await click(root, 'wizard-next');
    await back(root);
    fake.title = 'Their title';
    fake.version++;

    await typeText(root, 'Only my text');
    await click(root, 'wizard-next');
    await click(root, 'wizard-reload');

    expect(value(root, '#wz-title')).toBe('Their title');
    expect((root.querySelector('[data-testid="wizard-text"]') as HTMLTextAreaElement).value).toBe('Only my text');
  });
});

describe('the close button', () => {
  it('saveFails_NotesItOnceThenLeavesOnTheSecondPress', async () => {
    const root = await mountWizard();
    await click(root, 'wizard-next');
    await back(root);
    fake.failEditsWith = { status: 500, code: 'Server.Error' };
    await typeTitle(root, 'Never saved');

    await click(root, 'wizard-close');
    expect(root.querySelector('[data-testid="wizard-close-hint"]')).not.toBeNull();
    expect(router.currentRoute.value.path).not.toBe('/groups/group-1');

    await click(root, 'wizard-close');
    expect(router.currentRoute.value.path).toBe('/groups/group-1');
  });

  it('versionConflict_NotesItOnceThenLeaves', async () => {
    const root = await mountWizard();
    await click(root, 'wizard-next');
    await back(root);
    fake.title = 'Their title';
    fake.version++;
    await typeTitle(root, 'My title');

    await click(root, 'wizard-close');
    expect(alerts(root).join()).toContain('Someone else changed this case');
    expect(root.querySelector('[data-testid="wizard-close-hint"]')).not.toBeNull();
    expect(fake.title).toBe('Their title');

    await click(root, 'wizard-close');
    expect(router.currentRoute.value.path).toBe('/groups/group-1');
    expect(fake.title).toBe('Their title');
  });

  it('saveWorks_LeavesAtOnce', async () => {
    const root = await mountWizard();
    await typeTitle(root, 'Saved');

    await click(root, 'wizard-close');

    expect(fake.title).toBe('Saved');
    expect(router.currentRoute.value.path).toBe('/groups/group-1');
  });
});

describe('text typed in decomposed Unicode', () => {
  it('lateUploadThenSave_ServerKeepsTheComposedFormAndTheSaveStillGoesThrough', async () => {
    const root = await mountWizard();
    await typeTitle(root, 'Cafe\u0301');
    await click(root, 'wizard-next'); // created: the server stores the composed form
    await back(root);
    fake.version++; // a file landed meanwhile
    (root.querySelector('#wz-accno') as HTMLInputElement).value = 'A1';
    (root.querySelector('#wz-accno') as HTMLInputElement).dispatchEvent(new Event('input'));
    await settle();

    await click(root, 'wizard-next');

    expect(alerts(root).join()).not.toContain('Someone else');
    expect(fake.accessionNo).toBe('A1');
  });
});
