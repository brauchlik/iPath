// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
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
const drafts = await import('../../src/content/commentDrafts');

// DUP1: a phone keyboard keeps the last word "composing"; v-model ignores the box until the composition ends, and the Send button keeps the
// focus, so it never does. jsdom cannot run a keyboard: the composition is simulated (compositionstart, the value set, no input event).
const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 5; i++) await nextTick();
};

function mount() {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({
    setup: () => () => h(CaseDiscussion, { caseId: 'case-d', documentId: null, comments: [], commentCount: 0, commentsHidden: false, images: [], canComment: true }),
  });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } })).mount(root);
  mounted.push({ app, root });
  return root;
}

// "Invented text": the draft (the bound value) holds the words before the composing one; the box holds all of it.
function composing(root: HTMLElement) {
  const box = root.querySelector('textarea')!;
  box.dispatchEvent(new Event('focus'));
  box.value = 'Reads like a normal';
  box.dispatchEvent(new Event('input'));
  box.dispatchEvent(new Event('compositionstart'));
  box.value = 'Reads like a normal specimen';
  return box;
}

beforeEach(() => {
  localStorage.clear();
  drafts.setDraftOwner(null);
  drafts.setDraftOwner('user-d');
});

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  drafts.setDraftOwner(null);
  localStorage.clear();
  vi.clearAllMocks();
});

describe('DUP1 send', () => {
  it('send_PostsTheTextInTheBox_NotTheStaleDraft_AndEmptiesTheBox', async () => {
    postComment.mockResolvedValue({ ok: true, status: 201, data: { id: 'x' } });
    const root = mount();
    const box = composing(root);
    await flush();
    expect(drafts.getDraft(drafts.draftKey('case-d', null))).toBe('Reads like a normal');

    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();

    expect(postComment).toHaveBeenCalledTimes(1);
    expect(postComment.mock.calls[0]![1]).toBe('Reads like a normal specimen');
    expect(box.value).toBe('');
    expect(drafts.getDraft(drafts.draftKey('case-d', null))).toBe('');
  });

  it('send_WhileASendIsInFlight_DisablesTheButtonAndPostsOnce', async () => {
    let finish: (value: unknown) => void = () => {};
    postComment.mockReturnValue(new Promise((resolve) => { finish = resolve; }));
    const root = mount();
    composing(root);
    await flush();
    const form = root.querySelector('form')!;

    form.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();
    form.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();

    expect((root.querySelector('[data-testid="comment-send"]') as HTMLButtonElement).disabled).toBe(true);
    expect(postComment).toHaveBeenCalledTimes(1);
    finish({ ok: true, status: 201, data: { id: 'x' } });
    await flush();
  });

  it('retryAfterAFailedSend_CarriesTheSameId_AndTheNextCommentANewOne', async () => {
    postComment.mockResolvedValueOnce({ ok: false, status: 500, code: null }).mockResolvedValue({ ok: true, status: 201, data: { id: 'x' } });
    const root = mount();
    const box = root.querySelector('textarea')!;
    const send = async (text: string) => {
      box.dispatchEvent(new Event('focus'));
      box.value = text;
      box.dispatchEvent(new Event('input'));
      await flush();
      root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
      await flush();
    };

    await send('First words');
    await send('First words');
    await send('Next words');

    const ids = postComment.mock.calls.map((call) => call[6] as string);
    expect(ids[0]).toMatch(/^[0-9a-f-]{36}$/);
    expect(ids[1]).toBe(ids[0]);
    expect(ids[2]).not.toBe(ids[0]);
  });
});
