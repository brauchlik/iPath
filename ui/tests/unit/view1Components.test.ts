// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, type App } from 'vue';
import { createMemoryHistory, createRouter } from 'vue-router';
import { createI18n } from 'vue-i18n';
import type { CaseComment, CaseImage, DocumentNode } from '../../src/api/types';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import type { StoredFile } from '../../src/content/documentTree';

const postComment = vi.fn();
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getCommentForms: () => Promise.resolve({ ok: true, data: { site: null, matchedAt: null, forms: [] } }),
  postComment: (...args: unknown[]) => postComment(...args) as unknown,
  editComment: vi.fn(), lockComment: vi.fn(), revealHiddenOpinions: vi.fn(), deleteComment: vi.fn(),
}));
// The real viewer needs OpenSeadragon and a canvas; the page-level checks only need what it exposes.
const viewerState: { region: unknown; thumbnail: string | null } = { region: null, thumbnail: null };
vi.mock('../../src/components/SlideViewer.vue', () => ({
  default: defineComponent({
    props: { source: { type: Object, default: null }, label: { type: String, default: '' }, region: { type: Object, default: null } },
    setup: (props, { expose }) => {
      expose({ currentRegion: () => viewerState.region, captureThumbnail: () => viewerState.thumbnail });
      return () => h('div', { 'data-testid': 'slide-viewer', 'data-region': props.region ? JSON.stringify(props.region) : '' });
    },
  }),
}));

const { default: CommentThumbnail } = await import('../../src/components/CommentThumbnail.vue');
const { default: CaseDiscussion } = await import('../../src/components/CaseDiscussion.vue');
const { default: CaseFileViewer } = await import('../../src/components/CaseFileViewer.vue');
const drafts = await import('../../src/content/commentDrafts');

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 6; i++) await nextTick();
};

function mountWith(render: () => ReturnType<typeof h>) {
  const root = document.createElement('div');
  document.body.append(root);
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/:rest(.*)*', component: defineComponent({ render: () => h('div') }) }] });
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } });
  const app = createApp({ render });
  app.use(router).use(i18n).mount(root);
  mounted.push({ app, root });
  return root;
}

beforeEach(() => {
  localStorage.clear();
  drafts.setDraftOwner(null);
  drafts.setDraftOwner('user-view1');
  viewerState.region = null;
  viewerState.thumbnail = null;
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

function file(id: string, kind: 'Image' | 'Wsi' | 'File', extra: Partial<CaseImage> = {}): CaseImage {
  return {
    id, position: kind === 'Image' ? 1 : 0, originalFileName: `${id}.bin`, contentType: kind === 'Wsi' ? 'application/zip' : 'image/png', size: 10, original: `/api/images/${id}`,
    thumbnails: kind === 'File' ? null : { small: `/api/images/${id}/small`, medium: '', large: '' }, available: true, kind, download: `/api/files/${id}`, ...extra,
  };
}
const stored = (f: CaseImage): StoredFile => ({ id: f.id, file: f, title: f.id, description: null, stain: null, magnification: null });
const region = { x: 0.25, y: 0.5, width: 0.125, height: 0.25 };

describe('CommentThumbnail', () => {
  const render = (comment: { id: string; documentId: string | null; viewRegion?: typeof region & { thumbnail?: string | null } | null }, document: StoredFile | null) =>
    mountWith(() => h(CommentThumbnail, { comment, caseId: 'case-1', document }));

  it('image_ShowsItsSmallThumbnail_AndLinksToTheImagePage', () => {
    const root = render({ id: 'c1', documentId: 'img' }, stored(file('img', 'Image')));

    const link = root.querySelector<HTMLAnchorElement>('[data-testid="comment-thumbnail"]')!;
    expect(link.dataset.mode).toBe('image');
    expect(link.getAttribute('href')).toBe('/cases/case-1/images/img');
    expect(link.querySelector('img')!.getAttribute('src')).toBe('/api/images/img/small');
    expect(root.querySelector('[data-testid="comment-thumbnail-frame"]')).toBeNull();
  });

  it('slideWithoutAView_ShowsItsSmallThumbnailWithoutAFrame', () => {
    const root = render({ id: 'c1', documentId: 'w', viewRegion: null }, stored(file('w', 'Wsi')));

    expect(root.querySelector<HTMLElement>('[data-testid="comment-thumbnail"]')!.dataset.mode).toBe('image');
    expect(root.querySelector('[data-testid="comment-thumbnail-frame"]')).toBeNull();
    expect(root.querySelector('a')!.getAttribute('href')).toBe('/cases/case-1/images/w');
  });

  it('slideWithAViewAndACrop_ShowsTheCrop_AndLinksWithTheViewId', () => {
    const root = render({ id: 'c9', documentId: 'w', viewRegion: { ...region, thumbnail: 'QUJD' } }, stored(file('w', 'Wsi')));

    const link = root.querySelector<HTMLAnchorElement>('[data-testid="comment-thumbnail"]')!;
    expect(link.dataset.mode).toBe('crop');
    expect(link.getAttribute('href')).toBe('/cases/case-1/images/w?view=c9');
    expect(root.querySelector('[data-testid="comment-thumbnail-crop"]')!.getAttribute('src')).toBe('data:image/jpeg;base64,QUJD');
    expect(root.querySelector('[data-testid="comment-thumbnail-frame"]')).toBeNull();
  });

  it('slideWithAViewButNoCrop_ShowsTheSmallThumbnailWithAFrameAtTheArea', () => {
    const root = render({ id: 'c9', documentId: 'w', viewRegion: region }, stored(file('w', 'Wsi')));

    const link = root.querySelector<HTMLAnchorElement>('[data-testid="comment-thumbnail"]')!;
    const frame = root.querySelector<HTMLElement>('[data-testid="comment-thumbnail-frame"]')!;
    expect(link.dataset.mode).toBe('frame');
    expect(link.getAttribute('href')).toBe('/cases/case-1/images/w?view=c9');
    expect(link.querySelector('img')!.getAttribute('src')).toBe('/api/images/w/small');
    expect([frame.style.left, frame.style.top, frame.style.width, frame.style.height]).toEqual(['25%', '50%', '12.5%', '25%']);
  });

  it('cropThatCannotBeShown_FallsBackToThePlaceholder', async () => {
    const root = render({ id: 'c9', documentId: 'w', viewRegion: { ...region, thumbnail: 'QUJD' } }, stored(file('w', 'Wsi')));

    root.querySelector('[data-testid="comment-thumbnail-crop"]')!.dispatchEvent(new Event('error'));
    await flush();

    expect(root.querySelector('[data-testid="comment-thumbnail-crop"]')).toBeNull();
    expect(root.querySelector('[data-testid="image-unavailable"]')).not.toBeNull();
  });

  it('fileNotAvailable_ShowsThePlaceholder', () => {
    const root = render({ id: 'c1', documentId: 'img' }, stored(file('img', 'Image', { available: false })));

    expect(root.querySelector('[data-testid="image-unavailable"]')).not.toBeNull();
    expect(root.querySelector('img')).toBeNull();
  });

  it.each([
    ['a comment on the case', { id: 'c1', documentId: null }, null],
    ['a file', { id: 'c1', documentId: 'f' }, stored(file('f', 'File'))],
    ['a folder or an external slide (no stored file)', { id: 'c1', documentId: 'folder' }, null],
    ['a view on an image', { id: 'c1', documentId: 'img', viewRegion: { ...region, thumbnail: 'QUJD' } }, stored(file('img', 'Image'))],
  ])('%s', (name, comment, document) => {
    const root = render(comment, document);

    if (name === 'a view on an image') {
      // An image never carries a view; whatever the data says, it shows the plain thumbnail.
      expect(root.querySelector<HTMLElement>('[data-testid="comment-thumbnail"]')!.dataset.mode).toBe('image');
    } else {
      expect(root.querySelector('[data-testid="comment-thumbnail"]')).toBeNull();
    }
  });
});

function comment(id: string, documentId: string | null, extra: Partial<CaseComment> = {}): CaseComment {
  return {
    id, author: { userId: `u-${id}`, userName: `user-${id}`, city: null } as CaseComment['author'], text: `text ${id}`, postedOn: '2026-11-27T10:00:00Z', documentId,
    locked: true, canEdit: false, editableUntil: null, canLock: false, type: documentId ? 'Note' : 'Comment', removed: false, removedBy: null, canDelete: false, ...extra,
  };
}
const documents: DocumentNode[] = [
  { id: 'slide', kind: 'Wsi', title: 'Slide', description: null, stain: null, magnification: null, image: null, file: file('slide', 'Wsi'), children: [], externalSlide: null },
  { id: 'img', kind: 'Image', title: 'Image', description: null, stain: null, magnification: null, image: file('img', 'Image'), file: null, children: [], externalSlide: null },
  { id: 'folder', kind: 'Folder', title: 'Folder', description: null, stain: null, magnification: null, image: null, file: null, children: [], externalSlide: null },
];

function discussion(props: Record<string, unknown> = {}) {
  return mountWith(() => h(CaseDiscussion, {
    caseId: 'case-1', comments: [], commentCount: 0, commentsHidden: false, images: [], canComment: true, documents, ...props,
  }));
}

async function write(root: HTMLElement, text: string) {
  const box = root.querySelector<HTMLTextAreaElement>('textarea')!;
  box.value = text;
  box.dispatchEvent(new Event('input'));
  await flush();
}

describe('the comment box: Save view with comment', () => {
  const view = () => ({ region, thumbnail: 'QUJD' });

  beforeEach(() => {
    postComment.mockResolvedValue({ ok: true, status: 201, data: comment('new', 'slide') });
  });

  it('onASlide_TheBoxOffersTheCheckboxTickedByDefault', async () => {
    const root = discussion({ documentId: 'slide', currentView: view });
    await write(root, 'Look');

    const box = root.querySelector<HTMLInputElement>('[data-testid="save-view"]')!;
    expect(box.checked).toBe(true);
    expect(root.querySelector('[data-testid="save-view-row"]')!.textContent).toContain('Save view with comment');
  });

  it('ticked_SendsTheRegionAndThePictureReadAtSendTime', async () => {
    let current = { ...region };
    const root = discussion({ documentId: 'slide', currentView: () => ({ region: current, thumbnail: 'QUJD' }) });
    await write(root, 'Look');
    current = { x: 0.5, y: 0.5, width: 0.25, height: 0.25 };

    root.querySelector<HTMLButtonElement>('[data-testid="comment-send"]')!.click();
    await flush();

    expect(postComment).toHaveBeenCalledTimes(1);
    const args = postComment.mock.calls[0]!;
    expect(args[1]).toBe('Look');
    expect(args[2]).toBe('slide');
    expect(args[7]).toEqual({ x: 0.5, y: 0.5, width: 0.25, height: 0.25, thumbnail: 'QUJD' });
  });

  it('pictureNotReadable_SendsTheRegionWithoutAThumbnail', async () => {
    const root = discussion({ documentId: 'slide', currentView: () => ({ region, thumbnail: null }) });
    await write(root, 'Look');

    root.querySelector<HTMLButtonElement>('[data-testid="comment-send"]')!.click();
    await flush();

    expect(postComment.mock.calls[0]![7]).toEqual(region);
  });

  it('unticked_SendsNoView', async () => {
    const root = discussion({ documentId: 'slide', currentView: view });
    await write(root, 'Look');
    const box = root.querySelector<HTMLInputElement>('[data-testid="save-view"]')!;
    box.click();
    await flush();

    root.querySelector<HTMLButtonElement>('[data-testid="comment-send"]')!.click();
    await flush();

    expect(postComment.mock.calls[0]!.length).toBe(7);
  });

  it('viewerNotReady_BoxTicked_ShowsAHintAndSendsNothing', async () => {
    const root = discussion({ documentId: 'slide', currentView: () => null });
    await write(root, 'Look');

    root.querySelector<HTMLButtonElement>('[data-testid="comment-send"]')!.click();
    await flush();

    expect(postComment).not.toHaveBeenCalled();
    expect(root.querySelector('[data-testid="save-view-hint"]')!.textContent).toContain('Save view with comment');
  });

  it('viewerNotReady_ThenUnticked_HintGoesAndTheCommentIsSentWithoutAView', async () => {
    const root = discussion({ documentId: 'slide', currentView: () => null });
    await write(root, 'Look');
    root.querySelector<HTMLButtonElement>('[data-testid="comment-send"]')!.click();
    await flush();

    root.querySelector<HTMLInputElement>('[data-testid="save-view"]')!.click();
    await flush();
    expect(root.querySelector('[data-testid="save-view-hint"]')).toBeNull();
    root.querySelector<HTMLButtonElement>('[data-testid="comment-send"]')!.click();
    await flush();

    expect(postComment).toHaveBeenCalledTimes(1);
    expect(postComment.mock.calls[0]!.length).toBe(7);
  });

  it('afterASend_TheBoxIsTickedAgain_EvenWhenItWasUnticked', async () => {
    const root = discussion({ documentId: 'slide', currentView: view });
    await write(root, 'Look');
    root.querySelector<HTMLInputElement>('[data-testid="save-view"]')!.click();
    await flush();
    root.querySelector<HTMLButtonElement>('[data-testid="comment-send"]')!.click();
    await flush();
    expect(postComment).toHaveBeenCalledTimes(1);

    await write(root, 'Look again');

    expect(root.querySelector<HTMLInputElement>('[data-testid="save-view"]')!.checked).toBe(true);
  });

  it('slide_Phone_OffersTheCheckbox_AndSendsTheViewThroughThePostCall', async () => {
    const root = discussion({ documentId: 'slide', currentView: view, phone: true });
    await write(root, 'On the phone');

    expect(root.querySelector<HTMLInputElement>('[data-testid="save-view"]')!.checked).toBe(true);
    root.querySelector<HTMLButtonElement>('[data-testid="comment-send"]')!.click();
    await flush();

    expect(postComment).toHaveBeenCalledTimes(1);
    expect(postComment.mock.calls[0]![7]).toMatchObject({ x: expect.any(Number), width: expect.any(Number) });
  });

  it.each([
    ['an image or any other file (no currentView)', { documentId: 'img' }],
    ['a comment on the case', { documentId: null, currentView: view }],
  ])('%s_HasNoCheckbox_AndSendsNoView', async (_name, props) => {
    const root = discussion(props);
    await write(root, 'Plain');

    expect(root.querySelector('[data-testid="save-view"]')).toBeNull();
    root.querySelector<HTMLButtonElement>('[data-testid="comment-send"]')!.click();
    await flush();

    expect(postComment.mock.calls[0]!.length).toBe(7);
  });
});

describe('the comment lists', () => {
  const comments = [
    comment('on-slide', 'slide', { viewRegion: { ...region, thumbnail: 'QUJD' } }),
    comment('on-image', 'img'),
    comment('on-case', null),
    comment('on-folder', 'folder'),
    comment('gone', 'img', { removed: true, removedBy: 'Author', text: '' }),
  ];

  it('casePage_EveryCommentIsListedInOrder_ThumbnailsOnlyOnImageAndSlideComments', () => {
    const root = discussion({ comments, images: [file('img', 'Image')] });

    const rows = [...root.querySelectorAll('[data-testid="comment"]')];
    expect(rows.map((row) => row.querySelector('.tx')!.textContent)).toEqual(['text on-slide', 'text on-image', 'text on-case', 'text on-folder']);
    expect(rows.map((row) => row.querySelector('[data-testid="comment-thumbnail"]') !== null)).toEqual([true, true, false, false]);
    expect(root.querySelector('[data-testid="other-comments"]')).toBeNull();
  });

  it('everyThumbnailLink_HasItsOwnName_WithTheAuthorAndTheTime', () => {
    const root = discussion({
      comments: [
        comment('a', 'slide', { viewRegion: { ...region, thumbnail: 'QUJD' } }),
        comment('b', 'slide', { viewRegion: { ...region, thumbnail: 'QUJD' }, postedOn: '2026-11-27T11:30:00Z' }),
        comment('c', 'img', { postedOn: '2026-11-27T12:00:00Z' }),
      ],
      images: [file('img', 'Image')],
    });

    const names = [...root.querySelectorAll('[data-testid="comment-thumbnail"]')].map((link) => link.getAttribute('aria-label')!);

    expect(new Set(names).size).toBe(3);
    expect(names[0]).toMatch(/^Go to the marked area, comment by user-a, /);
    expect(names[2]).toMatch(/^Open the image, comment by user-c, /);
    expect(root.querySelector('[data-testid="comment-thumbnail"]')!.getAttribute('title')).toBeNull();
  });

  it('imagePanel_ListsOnlyTheCommentsOfTheOpenImage_AndTheBox_NoOtherComments', () => {
    const root = discussion({ comments, images: [{ ...file('img', 'Image'), position: 2 }], documentId: 'img', idPrefix: 'iv' });

    const mine = [...root.querySelectorAll('[data-testid="comment"], [data-testid="comment-removed"]')];
    expect(mine.map((row) => row.textContent?.includes('text on-image') || row.classList.contains('removed'))).toEqual([true, true]);
    expect(root.textContent).not.toContain('text on-slide');
    expect(root.textContent).not.toContain('text on-case');
    expect(root.textContent).not.toContain('text on-folder');
    expect(root.querySelector('#iv-discussion-heading')!.textContent).toContain('This image');
    expect(root.querySelector('[data-testid="comment-box"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="other-comment"], [data-testid="other-comments"]')).toBeNull();
    expect(root.textContent).not.toContain('Other comments');
  });

  it('otherComments_ListTheCaseAndTheOtherImagesInOrder_ReadOnly_OutsideThePanel', () => {
    const root = discussion({ comments, images: [{ ...file('img', 'Image'), position: 2 }], othersOf: 'img', 'data-testid': 'other-comments' });

    const section = root.querySelector('[data-testid="other-comments"]')!;
    expect(section.querySelector('h2')!.textContent).toContain('Other comments');
    expect(section.querySelector('.count')!.textContent).toBe('3');
    const others = [...root.querySelectorAll('[data-testid="other-comment"]')];
    expect(others.map((row) => row.querySelector('.tx')?.textContent ?? '')).toEqual(['text on-slide', 'text on-case', 'text on-folder']);
    expect(others[0]!.querySelector('[data-testid="comment-thumbnail"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="comment"], [data-testid="comment-removed"]')).toBeNull();
    expect(root.querySelector('[data-testid="comment-box"], textarea, [data-testid="comment-more"], [data-testid="edit-comment"], [data-testid="delete-comment"], [data-testid="lock-opinion"]')).toBeNull();
    // Visible, not collapsed, and not part of the drawer over the image.
    expect(section.closest('details, [data-testid="image-comments-panel"]')).toBeNull();
  });

  it('otherComments_OnAnotherImageWithoutAThumbnail_KeepTheOnImageText', () => {
    const odd = [comment('here', 'slide'), comment('there', 'img', { documentId: 'missing-from-tree' })];
    const root = discussion({ comments: odd, images: [{ ...file('missing-from-tree', 'Image'), position: 3 }], othersOf: 'slide', documents: [] });

    const text = root.querySelector('[data-testid="other-comment"] [data-testid="comment-on-image"]')!.textContent;
    expect(text).toContain('on image 3');
  });

  it('otherComments_NoneToShow_NoSection', () => {
    const root = discussion({ comments: [comment('only', 'img')], images: [file('img', 'Image')], othersOf: 'img' });

    expect(root.querySelector('.discussion')).toBeNull();
  });

  it('theThumbnail_SitsAtTheRightOfTheText_AsASiblingOfTheTextColumn_AtTheNamedSize', () => {
    const root = discussion({ comments: [comment('a', 'img')], images: [file('img', 'Image')] });

    const row = root.querySelector('[data-testid="comment"]')!;
    const thumbnail = row.querySelector<HTMLElement>('[data-testid="comment-thumbnail"]')!;
    expect(thumbnail.parentElement).toBe(row);
    expect(thumbnail.previousElementSibling!.classList.contains('ann-body')).toBe(true);
    expect(row.querySelector('.ann-body [data-testid="comment-thumbnail"]')).toBeNull();
    expect(thumbnail.style.getPropertyValue('--cth-size')).toBe('60px');
  });
});

describe('the viewer wrapper hands the comment box its view', () => {
  const files = (kind: 'Image' | 'Wsi') => [stored(file('f', kind))];
  const mount = (kind: 'Image' | 'Wsi', extra: Record<string, unknown> = {}) => {
    const seen: { view: unknown }[] = [];
    const root = mountWith(() => h(CaseFileViewer, {
      files: files(kind), index: 0, previous: null, next: null, fileLink: () => '/x', commentsOpen: true, ...extra,
    }, { comments: (slot: { view: unknown }) => { seen.push(slot); return h('i'); } }));
    return { root, seen };
  };

  it('aSlide_GetsAFunctionThatReadsRegionAndThumbnailFromTheViewer', async () => {
    viewerState.region = region;
    viewerState.thumbnail = 'QUJD';
    const { seen } = mount('Wsi');
    await flush();

    const view = seen.at(-1)!.view as () => unknown;
    expect(typeof view).toBe('function');
    expect(view()).toEqual({ region, thumbnail: 'QUJD' });
  });

  it('aSlideThatIsNotOpenYet_GivesNoView', async () => {
    const { seen } = mount('Wsi');
    await flush();

    expect((seen.at(-1)!.view as () => unknown)()).toBeNull();
  });

  it('anImage_GetsNoViewFunction', async () => {
    const { seen } = mount('Image');
    await flush();

    expect(seen.at(-1)!.view).toBeNull();
  });

  it('theRegionOfTheAddress_ReachesTheViewer', async () => {
    const { root } = mount('Wsi', { region });
    await flush();

    expect(JSON.parse(root.querySelector<HTMLElement>('[data-testid="slide-viewer"]')!.dataset.region!)).toEqual(region);
  });
});
