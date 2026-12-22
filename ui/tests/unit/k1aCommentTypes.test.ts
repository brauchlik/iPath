// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import type { CaseComment, CommentType } from '../../src/api/types';

const postComment = vi.fn();
const deleteComment = vi.fn();
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getCommentForms: () => Promise.resolve({ ok: true, data: { site: null, matchedAt: null, forms: [] } }),
  postComment: (...args: unknown[]) => postComment(...args) as unknown,
  deleteComment: (...args: unknown[]) => deleteComment(...args) as unknown,
  editComment: vi.fn(), lockComment: vi.fn(), revealHiddenOpinions: vi.fn(),
}));

const { default: CaseDiscussion } = await import('../../src/components/CaseDiscussion.vue');
const { defaultType, labelledType, offeredTypes, showsTypeSelect } = await import('../../src/content/commentTypes');
const drafts = await import('../../src/content/commentDrafts');

// K1a: which comment types the box offers, the type label, the tombstone and the delete confirmation.
describe('offeredTypes', () => {
  it.each([
    [['Comment'], false, ['Comment']],
    [['FinalAssessment', 'Comment'], false, ['Comment', 'FinalAssessment']],
    [['Comment', 'FinalAssessment', 'FollowUp'], false, ['Comment', 'FinalAssessment', 'FollowUp']],
    [['FollowUp'], false, ['FollowUp']],
    [[], false, []],
    [['Comment', 'FinalAssessment'], true, []],
    [['Note'], false, []],
  ] as const)('offeredTypes_Writable%j_OnImage%s_Gives%j', (writable, onImage, expected) => {
    expect(offeredTypes(writable as readonly CommentType[], onImage)).toEqual(expected);
  });

  it('offeredTypes_NothingListed_IsEmpty', () => {
    expect(offeredTypes(undefined, false)).toEqual([]);
  });

  it.each([[['Comment'], false], [['Comment', 'FollowUp'], true], [[], false]] as const)('showsTypeSelect_Offered%j_Is%s', (offered, shows) => {
    expect(showsTypeSelect(offered as readonly CommentType[])).toBe(shows);
  });

  it.each([[['Comment', 'FinalAssessment'], 'Comment'], [['FinalAssessment', 'FollowUp'], 'FinalAssessment'], [[], null]] as const)('defaultType_%j_Is%s', (offered, expected) => {
    expect(defaultType(offered as readonly CommentType[])).toBe(expected);
  });

  it.each([['FinalAssessment', true], ['FollowUp', true], ['Comment', false], ['Note', false], [null, false]] as const)('labelledType_%s_Is%s', (type, expected) => {
    expect(labelledType(type)).toBe(expected);
  });
});

const mounted: { app: App; root: HTMLElement }[] = [];
const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } });
const flush = async () => {
  for (let i = 0; i < 5; i++) await nextTick();
};
const person = { userId: 'u', userName: 'anna', fullName: null, city: null } as unknown as CaseComment['author'];
const live = (id: string, type: CommentType, canDelete = false): CaseComment => ({
  id, author: person, text: `Text ${id}`, postedOn: '2026-11-12T10:00:00Z', documentId: null, locked: true, canEdit: false, editableUntil: null, canLock: false,
  type, removed: false, removedBy: null, canDelete,
});
const tombstone = (id: string, removedBy: 'Author' | 'Manager'): CaseComment => ({
  id, author: person, text: '', postedOn: '2026-11-12T10:00:00Z', documentId: null, locked: true, canEdit: false, editableUntil: null, canLock: false,
  type: null, removed: true, removedBy, canDelete: false,
});

function mount(props: { comments?: CaseComment[]; writableTypes?: CommentType[]; documentId?: string; morphology?: CommentType[] } = {}) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({
    render: () => h(CaseDiscussion, {
      caseId: 'case-k', documentId: props.documentId ?? null, comments: props.comments ?? [], commentCount: 0, commentsHidden: false, images: [], canComment: true,
      writableTypes: props.writableTypes ?? ['Comment'], morphology: props.morphology,
    }),
  });
  app.use(i18n()).mount(root);
  mounted.push({ app, root });
  return root;
}

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  localStorage.clear();
  vi.clearAllMocks();
});

describe('comment box type select', () => {
  it('select_OnlyCommentWritable_IsNotShown', () => {
    const root = mount({ writableTypes: ['Comment'] });

    expect(root.querySelector('[data-testid="comment-type"]')).toBeNull();
  });

  it('select_ConsultantAndSenderAndAdmin_ShowsOnlyWhatTheServerListed', () => {
    const root = mount({ writableTypes: ['Comment', 'FinalAssessment'] });

    const options = [...root.querySelectorAll('[data-testid="comment-type"] option')].map((o) => (o as HTMLOptionElement).value);

    expect(options).toEqual(['Comment', 'FinalAssessment']);
  });

  it('select_OnAnImage_IsNeverShownAndNoTypeIsSent', async () => {
    drafts.setDraftOwner('user-k');
    postComment.mockResolvedValue({ ok: true, data: live('n', 'Note') });
    const root = mount({ writableTypes: ['Comment', 'FinalAssessment', 'FollowUp'], documentId: 'img-1' });
    const box = root.querySelector('textarea')!;
    box.value = 'A note';
    box.dispatchEvent(new Event('input'));
    await flush();

    expect(root.querySelector('[data-testid="comment-type"]')).toBeNull();
    root.querySelector<HTMLFormElement>('[data-testid="comment-box"]')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();

    expect(postComment).toHaveBeenCalledWith('case-k', 'A note', 'img-1', null, null, null, expect.any(String));
  });

  it('send_ChosenType_IsSentWithTheComment', async () => {
    drafts.setDraftOwner('user-k');
    postComment.mockResolvedValue({ ok: true, data: live('a', 'FinalAssessment') });
    const root = mount({ writableTypes: ['Comment', 'FinalAssessment'] });
    const select = root.querySelector<HTMLSelectElement>('[data-testid="comment-type"]')!;
    select.value = 'FinalAssessment';
    select.dispatchEvent(new Event('change'));
    const box = root.querySelector('textarea')!;
    box.value = 'My assessment';
    box.dispatchEvent(new Event('input'));
    await flush();

    root.querySelector<HTMLFormElement>('[data-testid="comment-box"]')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();

    expect(postComment).toHaveBeenCalledWith('case-k', 'My assessment', null, 'FinalAssessment', null, null, expect.any(String));
  });
});

// K1c: the picker shows for a writable type whose morphology field is on; without a loaded value set (none given here) it is the plain code box.
describe('K1c morphology picker in the box', () => {
  const type = (value: string) => {
    const select = document.querySelector<HTMLSelectElement>('[data-testid="comment-type"]')!;
    select.value = value;
    select.dispatchEvent(new Event('change'));
  };

  it('picker_TypeWithTheFieldOn_IsShownAndItsCodeIsSent', async () => {
    drafts.setDraftOwner('user-k');
    postComment.mockResolvedValue({ ok: true, data: live('a', 'Comment') });
    const root = mount({ writableTypes: ['Comment', 'FinalAssessment'], morphology: ['Comment'] });
    const pick = root.querySelector<HTMLInputElement>('[data-testid="morphology-plain"]')!;
    pick.value = '9902/0';
    pick.dispatchEvent(new Event('input'));
    const box = root.querySelector('textarea')!;
    box.value = 'Squamous.';
    box.dispatchEvent(new Event('input'));
    await flush();

    root.querySelector<HTMLFormElement>('[data-testid="comment-box"]')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await flush();

    expect(postComment).toHaveBeenCalledWith('case-k', 'Squamous.', null, 'Comment', '9902/0', null, expect.any(String));
  });

  it('picker_TypeWithTheFieldOff_IsHidden_AndChangingTheTypeHidesIt', async () => {
    const root = mount({ writableTypes: ['Comment', 'FinalAssessment'], morphology: ['Comment'] });
    expect(root.querySelector('[data-testid="comment-morphology-box"]')).not.toBeNull();

    type('FinalAssessment');
    await flush();

    expect(root.querySelector('[data-testid="comment-morphology-box"]')).toBeNull();
  });

  it('picker_OnAnImage_IsNeverShown', () => {
    const root = mount({ documentId: 'img-1', morphology: ['Comment'] });

    expect(root.querySelector('[data-testid="comment-morphology-box"]')).toBeNull();
  });

  it('picker_NoTypeWithTheFieldOn_IsHidden', () => {
    const root = mount({ writableTypes: ['Comment'] });

    expect(root.querySelector('[data-testid="comment-morphology-box"]')).toBeNull();
  });
});

describe('K1b edit of a comment that only has a form', () => {
  it('saveEdit_FormCommentWithEmptyText_IsSent_PlainCommentWithEmptyTextIsNot', async () => {
    const { editComment } = await import('../../src/api/content');
    (editComment as ReturnType<typeof vi.fn>).mockResolvedValue({ ok: true, data: live('f', 'Comment') });
    const withForm: CaseComment = { ...live('f', 'Comment'), text: '', canEdit: true, editableUntil: '2026-11-12T10:15:00Z', locked: false, morphologyCode: '8140/3', form: { questionnaireId: 'q', versionId: 'v', response: '{}' } };
    const plain: CaseComment = { ...live('p', 'Comment'), canEdit: true, editableUntil: '2026-11-12T10:15:00Z', locked: false };
    const root = mount({ comments: [withForm, plain] });
    const saveFor = async (index: number, text: string) => {
      root.querySelectorAll<HTMLButtonElement>('[data-testid="edit-comment"]')[index]!.click();
      await flush();
      const box = root.querySelector<HTMLTextAreaElement>('.edit-comment textarea')!;
      box.value = text;
      box.dispatchEvent(new Event('input'));
      root.querySelector<HTMLFormElement>('.edit-comment')!.dispatchEvent(new Event('submit', { cancelable: true }));
      await flush();
    };

    await saveFor(0, '');
    expect(editComment).toHaveBeenCalledWith('case-k', 'f', '', null);

    (editComment as ReturnType<typeof vi.fn>).mockClear();
    await saveFor(1, '');
    expect(editComment).not.toHaveBeenCalled();
    expect(root.querySelector('.edit-comment .err')).not.toBeNull();
  });
});

describe('one choice or none', () => {
  it('singleNonCommentType_ShowsWhichTypeWillBePosted_NoSelect', () => {
    const root = mount({ writableTypes: ['FinalAssessment'] });

    expect(root.querySelector('[data-testid="comment-type-single"]')!.textContent).toBe('shell.commentType.single');
    expect(root.querySelector('[data-testid="comment-type"]')).toBeNull();
  });

  it('singleCommentType_ShowsNoLabel', () => {
    const root = mount({ writableTypes: ['Comment'] });

    expect(root.querySelector('[data-testid="comment-type-single"]')).toBeNull();
  });

  it('nothingWritableOnTheCase_NoBoxButTheReason', () => {
    const root = mount({ writableTypes: [] });

    expect(root.querySelector('[data-testid="comment-box"]')).toBeNull();
    expect(root.querySelector('[data-testid="no-writable-type"]')!.textContent).toBe('shell.commentType.none');
  });

  it('nothingWritableOnAnImage_TheNoteBoxStays', () => {
    const root = mount({ writableTypes: [], documentId: 'img-1' });

    expect(root.querySelector('[data-testid="comment-box"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="no-writable-type"]')).toBeNull();
  });
});

describe('type label and tombstone', () => {
  it('thread_FinalAssessmentAndFollowUp_GetALabelCommentAndNoteDoNot', () => {
    const root = mount({ comments: [live('1', 'Comment'), live('2', 'FinalAssessment'), live('3', 'FollowUp'), live('4', 'Note')] });

    const labels = [...root.querySelectorAll('[data-testid="comment-type-label"]')].map((l) => l.textContent);

    expect(labels).toEqual(['shell.commentType.FinalAssessment', 'shell.commentType.FollowUp']);
  });

  it('thread_Tombstone_ShowsOnlyTheRemovalLineKeepsItsPlaceAndIsNotCounted', () => {
    const root = mount({ comments: [live('1', 'Comment'), tombstone('2', 'Manager'), live('3', 'Comment'), tombstone('4', 'Author')] });

    const items = [...root.querySelectorAll('ol.thread > li')];

    expect(items.map((li) => li.getAttribute('data-testid'))).toEqual(['comment', 'comment-removed', 'comment', 'comment-removed']);
    expect(items[1]!.textContent).toContain('shell.case.removedByModerator');
    expect(items[3]!.textContent).toContain('shell.case.removedByAuthor');
    expect(items[1]!.querySelector('[data-testid="comment-type-label"], .av, p.tx')).toBeNull();
    expect(root.querySelector('.count')!.textContent).toBe('2');
  });
});

describe('delete', () => {
  it('delete_OnlyForWhoMayAndAskedFirst_NothingIsSentBeforeTheConfirmation', async () => {
    deleteComment.mockResolvedValue({ ok: true, data: tombstone('1', 'Manager') });
    const root = mount({ comments: [live('1', 'Comment', true), live('2', 'Comment', false)] });
    expect(root.querySelectorAll('[data-testid="delete-comment"]')).toHaveLength(1);

    root.querySelector<HTMLButtonElement>('[data-testid="delete-comment"]')!.click();
    await flush();

    expect(root.querySelector('[data-testid="delete-confirm"]')!.textContent).toBe('shell.case.removeConfirm');
    expect(deleteComment).not.toHaveBeenCalled();

    root.querySelector<HTMLButtonElement>('[data-testid="delete-confirmed"]')!.click();
    await flush();

    expect(deleteComment).toHaveBeenCalledWith('case-k', '1');
  });

  it('delete_Cancel_SendsNothingAndFoldsTheQuestion', async () => {
    const root = mount({ comments: [live('1', 'Comment', true)] });
    root.querySelector<HTMLButtonElement>('[data-testid="delete-comment"]')!.click();
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="delete-cancel"]')!.click();
    await flush();

    expect(deleteComment).not.toHaveBeenCalled();
    expect(root.querySelector('[data-testid="delete-confirm"]')).toBeNull();
  });
});
