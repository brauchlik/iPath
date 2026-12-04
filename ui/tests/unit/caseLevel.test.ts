import { describe, expect, it } from 'vitest';
import { levelMove } from '../../src/content/browse';
import { levelNav, levelOf, moveTarget, type LevelInput } from '../../src/content/caseLevel';

const base: LevelInput = {
  caseId: 'case-1', groupId: 'group-1', folderId: null, parentFolderId: null, listQuery: null, imageId: null,
  caseNeighbours: { previousId: 'case-0', nextId: 'case-2', listPage: 1 },
  imageNeighbours: null,
};

describe('levelOf', () => {
  it.each([
    [{ folderId: null, imageId: null }, 'case'],
    [{ folderId: 'F1', imageId: null }, 'folder'],
    [{ folderId: null, imageId: 'img' }, 'image'],
    [{ folderId: 'F1', imageId: 'img' }, 'image'],
  ] as const)('levelOf_%j_%s', (input, expected) => {
    expect(levelOf(input)).toBe(expected);
  });
});

describe('levelNav on the case level', () => {
  const nav = levelNav(base);

  it('levelNav_Case_PreviousAndNextAreTheNeighbouringCases', () => {
    expect([nav.previous, nav.next]).toEqual(['/cases/case-0', '/cases/case-2']);
    expect(nav.replace).toBe(false);
  });

  it('levelNav_Case_UpIsTheListWithTheCaseHighlighted', () => {
    expect(nav.up).toEqual({ path: '/groups/group-1', query: { case: 'case-1' } });
  });

  it('levelNav_CaseOnThirdListPage_UpIsThatPage', () => {
    const third = levelNav({ ...base, caseNeighbours: { previousId: null, nextId: null, listPage: 3 } });
    expect(third.up).toEqual({ path: '/groups/group-1', query: { page: '3', case: 'case-1' } });
  });

  it('levelNav_CaseWithoutNeighbours_OffersOnlyUp', () => {
    const none = levelNav({ ...base, caseNeighbours: null });
    expect(none.steps).toBe(false);
    expect(moveTarget(none, 'next')).toBeNull();
    expect(moveTarget(none, 'up')).not.toBeNull();
  });

  it('levelNav_FirstCase_NoPrevious', () => {
    const first = levelNav({ ...base, caseNeighbours: { previousId: null, nextId: 'case-2', listPage: 1 } });
    expect([first.previous, first.next]).toEqual([null, '/cases/case-2']);
  });
});

describe('levelNav on the folder level', () => {
  it('levelNav_FolderAtTheRoot_UpIsTheCaseGallery_AndTheArrowsHaveNowhereToGo', () => {
    const nav = levelNav({ ...base, folderId: 'F1' });
    expect(nav.level).toBe('folder');
    expect(nav.up).toEqual({ path: '/cases/case-1', query: {} });
    expect([nav.previous, nav.next]).toEqual([null, null]);
    expect(moveTarget(nav, 'previous')).toBeNull();
  });

  it('levelNav_Subfolder_UpIsTheParentFolder', () => {
    const nav = levelNav({ ...base, folderId: 'F2', parentFolderId: 'F1' });
    expect(nav.up).toEqual({ path: '/cases/case-1', query: { folder: 'F1' } });
    expect(nav.hint).toEqual({ key: 'shell.browse.hint.folder', target: 'folder' });
  });
});

describe('levelNav on the image level', () => {
  const image: LevelInput = { ...base, imageId: 'img-2', imageNeighbours: { previousId: 'img-1', nextId: 'img-3' } };

  it('levelNav_Image_StepsWalkTheImagesAndReplaceTheAddress', () => {
    const nav = levelNav(image);
    expect([nav.previous, nav.next]).toEqual(['/cases/case-1/images/img-1', '/cases/case-1/images/img-3']);
    expect(nav.replace).toBe(true);
  });

  it('levelNav_ImageAtTheRoot_UpIsTheGalleryWithTheImageHighlighted', () => {
    expect(levelNav(image).up).toEqual({ path: '/cases/case-1', query: { image: 'img-2' } });
  });

  it('levelNav_ImageInAFolder_UpIsThatFolderWithTheImageHighlighted', () => {
    const nav = levelNav({ ...image, folderId: 'F1', parentFolderId: null });
    expect(nav.up).toEqual({ path: '/cases/case-1', query: { folder: 'F1', image: 'img-2' } });
  });

  it('levelNav_LastImage_NoNext', () => {
    const nav = levelNav({ ...image, imageNeighbours: { previousId: 'img-1', nextId: null } });
    expect(nav.next).toBeNull();
  });
});

// The keys: ← → are Previous and Next, u and Esc are Up, whatever the level; the target follows the level.
describe('keys and the level', () => {
  const key = (k: string) => ({ key: k, altKey: false, ctrlKey: false, metaKey: false, shiftKey: false });
  const press = (input: LevelInput, k: string) => {
    const move = levelMove(key(k));
    return move ? moveTarget(levelNav(input), move) : undefined;
  };
  const image: LevelInput = { ...base, folderId: 'F1', imageId: 'img-2', imageNeighbours: { previousId: 'img-1', nextId: 'img-3' } };

  it.each([
    ['ArrowRight', '/cases/case-1/images/img-3'],
    ['ArrowLeft', '/cases/case-1/images/img-1'],
    ['u', { path: '/cases/case-1', query: { folder: 'F1', image: 'img-2' } }],
    ['Escape', { path: '/cases/case-1', query: { folder: 'F1', image: 'img-2' } }],
  ])('key_%s_onAnImage', (k, expected) => {
    expect(press(image, k)).toEqual(expected);
  });

  it.each([
    ['ArrowRight', '/cases/case-2'],
    ['ArrowLeft', '/cases/case-0'],
    ['Escape', { path: '/groups/group-1', query: { case: 'case-1' } }],
  ])('key_%s_onACase', (k, expected) => {
    expect(press(base, k)).toEqual(expected);
  });

  it('key_ArrowRight_inAFolder_GoesNowhere', () => {
    expect(press({ ...base, folderId: 'F1' }, 'ArrowRight')).toBeNull();
  });

  it.each(['f', 'F', 'i', 'c'])('key_%s_isNotAMove', (k) => {
    expect(press(image, k)).toBeUndefined();
  });
});
