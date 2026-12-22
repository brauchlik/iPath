// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';

const postComment = vi.fn();
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getCommentForms: () => Promise.resolve({ ok: true, data: { site: null, matchedAt: null, forms: [] } }),
  postComment: (...args: unknown[]) => postComment(...args) as unknown,
  editComment: vi.fn(), lockComment: vi.fn(), revealHiddenOpinions: vi.fn(),
}));

const { default: CaseDiscussion } = await import('../../src/components/CaseDiscussion.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } });
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  vi.useRealTimers();
  vi.clearAllMocks();
});

const flush = async () => {
  for (let i = 0; i < 5; i++) await nextTick();
};

describe('CaseDiscussion drawer', () => {
  it('autoClose_ImageChangesBeforeTheTimer_DoesNotCloseTheNewImage', async () => {
    vi.useFakeTimers();
    postComment.mockResolvedValue({ ok: true, data: { id: 'x' } });
    const close = vi.fn();
    const { reactive } = await import('vue');
    const props = reactive({ caseId: 'c-s1', documentId: 'img1', comments: [], commentCount: 0, commentsHidden: false, images: [], canComment: true, closable: true, onClose: close });
    const root = document.createElement('div');
    document.body.append(root);
    const app = createApp({ render: () => h(CaseDiscussion, props) });
    app.use(i18n()).mount(root);
    mounted.push({ app, root });

    const box = root.querySelector('textarea') as HTMLTextAreaElement;
    box.value = 'hello';
    box.dispatchEvent(new Event('input'));
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();
    props.documentId = 'img2';
    await flush();
    vi.advanceTimersByTime(5000);
    expect(close).not.toHaveBeenCalled();
  });
});
