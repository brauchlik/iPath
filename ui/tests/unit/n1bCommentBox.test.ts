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
const { useLevelKeys } = await import('../../src/content/useLevelKeys');
const drafts = await import('../../src/content/commentDrafts');

// N1b: the comment box (one line, grows, Cancel, Send, the kept draft) and the keys while it has the focus (rule D6).
const mounted: { app: App; root: HTMLElement }[] = [];
const move = vi.fn();
const comment = vi.fn();
const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } });
const flush = async () => {
  for (let i = 0; i < 5; i++) await nextTick();
};

// The case page's level keys (← → u f, and c that opens the box) next to the discussion, as CaseViewPage has them.
function mount(props: { documentId?: string; closable?: boolean; onClose?: () => void } = {}) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({
    setup() {
      useLevelKeys({ move, keys: { c: () => comment(), f: () => comment('f') } });
      return () => h(CaseDiscussion, {
        caseId: 'case-k', documentId: props.documentId ?? null, comments: [], commentCount: 0, commentsHidden: false, images: [], canComment: true,
        closable: props.closable ?? false, onClose: props.onClose,
      });
    },
  });
  app.use(i18n()).mount(root);
  mounted.push({ app, root });
  return root;
}

beforeEach(() => {
  localStorage.clear();
  drafts.setDraftOwner(null);
  drafts.setDraftOwner('user-k');
});

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  drafts.setDraftOwner(null);
  localStorage.clear();
  vi.useRealTimers();
  vi.clearAllMocks();
});

const key = (target: EventTarget, k: string) => target.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }));

describe('comment box keys', () => {
  it.each(['ArrowLeft', 'ArrowRight', 'u', 'f', 'c'])('keyInTheFocusedBox_%s_BelongsToTheText', async (k) => {
    const root = mount();
    const box = root.querySelector('textarea')!;
    box.focus();

    const notPrevented = key(box, k);

    expect(notPrevented).toBe(true);
    expect(move).not.toHaveBeenCalled();
    expect(comment).not.toHaveBeenCalled();
  });

  it.each([['ArrowRight', 'move'], ['c', 'comment']])('keyOutsideTheBox_%s_IsTheLevelKey', async (k, which) => {
    mount();

    key(document.body, k);

    expect(which === 'move' ? move : comment).toHaveBeenCalled();
  });
});

describe('comment box', () => {
  it('startsAsOneLine_GrowsOnFocus_FoldsOnBlurWhenEmpty', async () => {
    const root = mount();
    const form = root.querySelector('[data-testid="comment-box"]')!;
    const box = root.querySelector('textarea')!;
    expect(form.classList.contains('open')).toBe(false);
    expect(root.querySelector('[data-testid="comment-send"]')).toBeNull();

    box.dispatchEvent(new Event('focus'));
    await flush();
    expect(form.classList.contains('open')).toBe(true);
    expect(root.querySelector('[data-testid="comment-cancel"]')).not.toBeNull();

    box.dispatchEvent(new Event('blur'));
    await flush();
    expect(form.classList.contains('open')).toBe(false);
  });

  it('typing_KeepsTheDraft_ShowsDraftKept_DiscardRemovesIt', async () => {
    const root = mount();
    const box = root.querySelector('textarea')!;
    box.value = 'half a thought';
    box.dispatchEvent(new Event('input'));
    await flush();

    expect(drafts.getDraft(drafts.draftKey('case-k', null))).toBe('half a thought');
    expect(root.querySelector('[data-testid="draft-kept"]')).not.toBeNull();

    (root.querySelector('[data-testid="draft-discard"]') as HTMLButtonElement).click();
    await flush();
    expect(drafts.getDraft(drafts.draftKey('case-k', null))).toBe('');
    expect(root.querySelector('[data-testid="draft-kept"]')).toBeNull();
  });

  it('cancel_OnThePage_FoldsTheBox_TheDraftStays', async () => {
    const root = mount();
    const box = root.querySelector('textarea')!;
    box.dispatchEvent(new Event('focus'));
    box.value = 'later';
    box.dispatchEvent(new Event('input'));
    await flush();

    (root.querySelector('[data-testid="comment-cancel"]') as HTMLButtonElement).click();
    await flush();

    expect(root.querySelector('[data-testid="comment-box"]')!.classList.contains('open')).toBe(false);
    expect(drafts.getDraft(drafts.draftKey('case-k', null))).toBe('later');
  });

  it('cancel_InTheDrawer_ClosesIt_TheImageDraftStays', async () => {
    const close = vi.fn();
    const root = mount({ documentId: 'img-k', closable: true, onClose: close });
    const box = root.querySelector('textarea')!;
    box.dispatchEvent(new Event('focus'));
    box.value = 'on the image';
    box.dispatchEvent(new Event('input'));
    await flush();

    (root.querySelector('[data-testid="comment-cancel"]') as HTMLButtonElement).click();

    expect(close).toHaveBeenCalled();
    expect(drafts.getDraft(drafts.draftKey('case-k', 'img-k'))).toBe('on the image');
    expect(drafts.getDraft(drafts.draftKey('case-k', null))).toBe('');
  });

  it('send_ShowsSent_ThenFoldsTheBox_AndTheDraftIsGone', async () => {
    vi.useFakeTimers();
    postComment.mockResolvedValue({ ok: true, data: { id: 'x' } });
    const root = mount();
    const box = root.querySelector('textarea')!;
    box.dispatchEvent(new Event('focus'));
    box.value = 'done';
    box.dispatchEvent(new Event('input'));
    await flush();

    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();
    expect(root.querySelector('[data-testid="comment-send"]')!.textContent).toContain('shell.case.sent');
    expect(drafts.getDraft(drafts.draftKey('case-k', null))).toBe('');

    vi.advanceTimersByTime(1500);
    await flush();
    expect(root.querySelector('[data-testid="comment-box"]')!.classList.contains('open')).toBe(false);
  });

  it('aKeptDraft_OpensTheBoxWithItsText', async () => {
    drafts.setDraft(drafts.draftKey('case-k', null), 'from before the reload');

    const root = mount();

    expect(root.querySelector('textarea')!.value).toBe('from before the reload');
    expect(root.querySelector('[data-testid="comment-box"]')!.classList.contains('open')).toBe(true);
  });
});
