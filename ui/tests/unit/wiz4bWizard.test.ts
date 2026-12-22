// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, type Router } from 'vue-router';
import en from '../../src/locales/en.json';

// WIZ4b: the wizard's last page (R24, R26) against a small fake server that counts versions like the real one (every write counts, another version answers 409).
interface Fake {
  version: number;
  title: string;
  description: string;
  state: string;
  calls: string[];
  holdUploads: boolean;
  landing: (() => void)[];
  images: number;
  responses: { questionnaireId: string; response: string }[];
}

const fake: Fake = { version: 0, title: '', description: '', state: 'Draft', calls: [], holdUploads: false, landing: [], images: 0, responses: [] };
const conflict = { ok: false, status: 409, code: 'Case.VersionConflict', errors: {} };
const ok = <T,>(data: T) => ({ ok: true, status: 200, data });
const view = () => ({ id: 'case-1', version: fake.version, state: fake.state });

const form = {
  resourceType: 'Questionnaire', status: 'active', item: [{ linkId: 'grp', type: 'group', text: 'Neck', item: [{ linkId: 'lump', type: 'string', text: 'Lump' }] }],
};

vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve(ok([])),
  startCase: () => {
    fake.calls.push('start');
    fake.version = 1;
    return Promise.resolve(ok(view()));
  },
  editCase: (_id: string, version: number, fields: { title: string | null; description: string | null }) => {
    fake.calls.push(`edit@${version}`);
    if (version !== fake.version) return Promise.resolve(conflict);
    fake.title = fields.title ?? '';
    fake.description = fields.description ?? '';
    fake.version++;
    return Promise.resolve(ok(view()));
  },
  setCaseBodySite: (_id: string, version: number) => {
    fake.calls.push(`site@${version}`);
    fake.version++;
    return Promise.resolve(ok(view()));
  },
  publishCase: (_id: string, version: number) => {
    fake.calls.push(`publish@${version}`);
    if (version !== fake.version) return Promise.resolve(conflict);
    if (!fake.title && !fake.description && fake.responses.length === 0) return Promise.resolve({ ok: false, status: 400, code: 'Case.ContentRequired', errors: {} });
    fake.version++;
    fake.state = 'Published';
    return Promise.resolve(ok(view()));
  },
  getCase: () => Promise.resolve(ok({
    ...view(), title: fake.title, subtitle: null, accessionNo: null, caseType: null, description: fake.description || null, blindOpinions: false, bodySiteCode: 'C73', documents: [],
  })),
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
  getCaseResponses: () => Promise.resolve(ok(fake.responses.map((r) => ({
    questionnaireId: r.questionnaireId, questionnaireName: 'Neck form', versionId: 'v1', versionNumber: 1, versionStatus: 'Active', textMode: 'Summary', templates: [],
    questionnaire: JSON.stringify(form), response: r.response, savedOn: '2026-12-04T10:00:00Z',
  })))),
  getGroupForms: () => Promise.resolve(ok({ site: 'C73', matchedAt: 'C73', forms: [] })),
  saveCaseResponse: vi.fn(), removeCaseResponse: vi.fn(), requestCaseAssist: vi.fn(),
  discardCase: () => Promise.resolve(ok(undefined)),
  createCaseFolder: vi.fn(), removeCaseFolder: vi.fn(), removeCaseImage: vi.fn(), removeCaseImageOnLeave: vi.fn(),
  reorderCaseImages: () => Promise.resolve(ok(undefined)),
}));
vi.mock('../../src/api/valueSets', async (original) => {
  const none = () => Promise.resolve({ ok: false, status: 404, code: null, errors: {} });
  return {
    ...(await original<Record<string, unknown>>()),
    valueSetTitles: (_set: string, _lang: string, codes: string[]) => Promise.resolve(ok(Object.fromEntries(codes.map((code) => [code, code === 'C73' ? 'Thyroid gland' : code === 'C77.0' ? 'Neck lymph nodes' : ''])))),
    searchValueSet: none,
  };
});

const { default: CaseWizard } = await import('../../src/components/CaseWizard.vue');

const group = (valueSets: unknown = { effectiveTopography: 'icdo-topo' }) => ({
  id: 'group-1', name: 'Sample group', blindOpinions: 'Never', caseTemplate: null, caseTypes: [], hasGeneralForm: false, valueSets, caseAssist: false,
});

const mounted: { app: App; root: HTMLElement }[] = [];
let router: Router;

async function settle() {
  for (let i = 0; i < 12; i++) {
    await Promise.resolve();
    await nextTick();
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

async function mountWizard(draft: unknown = null, assist = false) {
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
  await router.push('/cases/case-1/wizard');
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } });
  const app = createApp({ render: () => h(CaseWizard, { group: { ...group(), caseAssist: assist } as never, draft: draft as never, onCreated: () => undefined }) });
  app.use(i18n).use(router).mount(root);
  mounted.push({ app, root });
  await settle();
  return root;
}

const draft = (over: Record<string, unknown> = {}) => ({
  id: 'case-1', version: 3, state: 'Draft', title: '', subtitle: null, accessionNo: null, caseType: null, description: null, blindOpinions: false, bodySiteCode: 'C73', documents: [],
  groupBlindOpinions: 'Never', ...over,
});

const q = (root: HTMLElement, id: string) => root.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
const click = async (root: HTMLElement, id: string) => {
  q(root, id)!.click();
  await settle();
};
const type = async (root: HTMLElement, selector: string, text: string) => {
  const input = root.querySelector(selector) as HTMLInputElement;
  input.value = text;
  input.dispatchEvent(new Event('input'));
  await settle();
};
const alerts = (root: HTMLElement) => Array.from(root.querySelectorAll('[role="alert"]')).map((node) => node.textContent ?? '');
const headerInput = (root: HTMLElement) => q(root, 'header-title-input') as HTMLInputElement | null;

async function toLastPage(root: HTMLElement) {
  await click(root, 'wizard-next'); // case -> body site
  await click(root, 'wizard-next'); // body site -> images
}

beforeEach(() => {
  Object.assign(fake, { version: 3, title: '', description: '', state: 'Draft', calls: [], holdUploads: false, landing: [], images: 0, responses: [] });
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

describe('the title is asked for on the images page (R24)', () => {
  it('noTitle_FieldOpenWithTheBodySiteNameAndTheHint', async () => {
    const root = await mountWizard(draft());
    await toLastPage(root);

    expect(headerInput(root)!.value).toBe('Thyroid gland');
    expect(q(root, 'header-title-hint')!.textContent).toBe('Please check the suggested title');
    expect(fake.calls).toEqual([]); // a suggestion is only a suggestion until it is saved
  });

  it('noBodySite_EmptyFieldNoHint', async () => {
    const root = await mountWizard(draft({ bodySiteCode: null }));
    await toLastPage(root);

    expect(headerInput(root)!.value).toBe('');
    expect(q(root, 'header-title-hint')).toBeNull();
  });

  it('aTitleTheUserTyped_IsNeverReplacedByTheSuggestion', async () => {
    const root = await mountWizard(draft({ title: 'My own title' }));
    await toLastPage(root);

    expect(headerInput(root)).toBeNull();
    expect(q(root, 'header-title')!.textContent).toBe('My own title');
    expect(q(root, 'header-title-hint')).toBeNull();
  });

  it('typedOverTheSuggestion_NoHintAnyMore_FinishLaterStoresTheTypedText', async () => {
    const root = await mountWizard(draft());
    await toLastPage(root);
    await type(root, '#wz-header-title', 'Nodule, 3 cm');
    expect(q(root, 'header-title-hint')).toBeNull();

    await click(root, 'finish-later');
    expect(fake.title).toBe('Nodule, 3 cm');
  });

  it('publish_SavesTheTitleThroughGuarded_ThenPublishesOnTheNewVersion_NoRedirect', async () => {
    const root = await mountWizard(draft());
    await toLastPage(root);
    // A file landed that the wizard was not told about (another tab, an uploader that was gone): the server's version is ahead of the wizard's.
    fake.version++;

    await click(root, 'wizard-publish');

    // the title write is refused once on the old version, repeated once on the new one (WIZFIX1 guarded), and Publish uses the version that write returned
    expect(fake.calls).toEqual(['edit@3', 'edit@4', 'publish@5']);
    expect(fake.title).toBe('Thyroid gland');
    expect(fake.state).toBe('Published');
    expect(alerts(root).join()).not.toContain('Someone else');
    expect(router.currentRoute.value.path).toBe('/cases/case-1');
  });

  it('emptyTitle_PublishIsRefusedAtTheField_NothingWritten_NoRedirect', async () => {
    const root = await mountWizard(draft({ bodySiteCode: null, description: 'Some text of my own' }));
    await toLastPage(root);

    await click(root, 'wizard-publish');

    expect(q(root, 'header-title-error')!.textContent).toBe('Please give the case a title before it is published.');
    expect(alerts(root).join()).not.toContain('Give the case a title, some text'); // there is text: no "nothing to publish" banner
    expect(fake.calls).toEqual([]);
    expect(q(root, 'wizard-case')).toBeNull();
    expect(router.currentRoute.value.path).toBe('/cases/case-1/wizard');
  });

  it('nothingToPublish_BannerStaysButTheUserIsNotSentAway', async () => {
    const root = await mountWizard(draft({ bodySiteCode: null }));
    await toLastPage(root);

    await click(root, 'wizard-publish');

    expect(alerts(root).join()).toContain('Give the case a title, some text of your own or answer a questionnaire');
    expect(q(root, 'wizard-images')).not.toBeNull();
    expect(q(root, 'wizard-case')).toBeNull();
  });
});

describe('the header under the title (R26)', () => {
  it('clinicalInformationFirst_ElseTheSummaryText', async () => {
    const withText = await mountWizard(draft({ title: 'T', description: 'Swelling for 3 weeks' }));
    await toLastPage(withText);
    expect(q(withText, 'header-text')!.textContent).toBe('Swelling for 3 weeks');
    expect(q(withText, 'header-text')!.getAttribute('data-kind')).toBe('clinical');
  });

  it('noClinicalInformation_TheSummaryTextOfTheAnswers', async () => {
    fake.responses = [{
      questionnaireId: 'qn-1',
      response: JSON.stringify({ resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [{ linkId: 'grp', item: [{ linkId: 'lump', answer: [{ valueString: 'firm, 2 cm' }] }] }] }),
    }];
    const root = await mountWizard(draft({ title: 'T' }));
    await toLastPage(root);
    await click(root, 'wizard-next'); // the case has a form: body site, questionnaire, then images
    expect(q(root, 'header-text')!.getAttribute('data-kind')).toBe('summary');
    expect(q(root, 'header-text')!.textContent).toContain('firm, 2 cm');
  });
});

const back = async (root: HTMLElement) => {
  (root.querySelector('.wz-foot button') as HTMLElement).click();
  await settle();
};
const pickSite = async (root: HTMLElement, code: string) => {
  await type(root, '[data-testid="site-plain"]', code);
  await click(root, 'site-plain-pick');
};
const written = () => fake.calls.filter((call) => call.startsWith('edit@'));

describe('an untouched suggestion is never saved (review fix)', () => {
  it('backAndForthWithAnotherSite_TheSuggestionFollowsTheSite_NothingStale_NothingWritten', async () => {
    const root = await mountWizard(draft());
    await toLastPage(root);
    expect(headerInput(root)!.value).toBe('Thyroid gland');

    await back(root);
    await pickSite(root, 'C77.0'); // saves the site and goes on to the last page

    expect(headerInput(root)!.value).toBe('Neck lymph nodes');
    expect(q(root, 'header-title-hint')).not.toBeNull();
    expect(fake.calls).toEqual(['site@3']); // the site was saved, no title ever
    expect(fake.title).toBe('');
  });

  it('backToPage1AndNext_DoesNotStoreTheSuggestion_ThePageShowsTheSavedTitle', async () => {
    const root = await mountWizard(draft());
    await toLastPage(root);

    await back(root);
    await back(root);
    expect((root.querySelector('#wz-title') as HTMLInputElement).value).toBe('');
    await click(root, 'wizard-next');
    await click(root, 'wizard-next');

    expect(written()).toEqual([]);
    expect(fake.title).toBe('');
    expect(headerInput(root)!.value).toBe('Thyroid gland'); // asked again on arrival
  });

  it.each(['finish-later', 'wizard-close'])('%s_WithAnUntouchedSuggestion_StoresNothing', async (button) => {
    const root = await mountWizard(draft());
    await toLastPage(root);

    await click(root, button);

    expect(written()).toEqual([]);
    expect(fake.title).toBe('');
    expect(router.currentRoute.value.path).toBe('/groups/group-1');
  });

  it('confirmedWithTheCheckButton_FinishLaterStoresIt', async () => {
    const root = await mountWizard(draft());
    await toLastPage(root);

    await click(root, 'header-title-done');
    await click(root, 'finish-later');

    expect(fake.title).toBe('Thyroid gland');
  });

  it('aTypedTitleSurvivesAChangeOfTheSite', async () => {
    const root = await mountWizard(draft());
    await toLastPage(root);
    await type(root, '#wz-header-title', 'My own title');

    await back(root);
    await pickSite(root, 'C77.0');

    expect(headerInput(root)).toBeNull(); // not asked: the title is the user's own
    expect(q(root, 'header-title')!.textContent).toBe('My own title');
    expect(q(root, 'header-title-hint')).toBeNull();
    await click(root, 'finish-later');
    expect(fake.title).toBe('My own title');
  });

  it('typingClearsTheTitleError', async () => {
    const root = await mountWizard(draft({ bodySiteCode: null }));
    await toLastPage(root);
    await click(root, 'wizard-publish');
    expect(q(root, 'header-title-error')).not.toBeNull();

    await type(root, '#wz-header-title', 'x');

    expect(q(root, 'header-title-error')).toBeNull();
  });

  it('assistGroup_ASitePickedOnTheSamePageUpdatesTheSuggestion', async () => {
    const root = await mountWizard(draft({ bodySiteCode: null }), true);
    await click(root, 'wizard-next'); // case -> images
    await click(root, 'wizard-next'); // images -> body site and questionnaire
    expect(headerInput(root)!.value).toBe('');

    await pickSite(root, 'C77.0');

    expect(headerInput(root)!.value).toBe('Neck lymph nodes');
    await pickSite(root, 'C73');
    expect(headerInput(root)!.value).toBe('Thyroid gland');
    expect(written()).toEqual([]);
  });
});
