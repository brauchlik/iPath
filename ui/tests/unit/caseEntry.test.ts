import { describe, expect, it } from 'vitest';
import type { CaseDetails, CaseRights } from '../../src/api/types';
import { resolveActions } from '../../src/content/actions';
import { caseActions, type CaseActionHandlers } from '../../src/content/caseActions';
import { caseTypeKey } from '../../src/content/caseTypes';
import { moveItem } from '../../src/content/imageOrder';

const none: CaseRights = { edit: false, addImages: false, publish: false, unpublish: false, discard: false, changeBlindOpinions: false };
const calls: string[] = [];
const handlers: CaseActionHandlers = {
  back: () => calls.push('back'), comment: () => calls.push('comment'), edit: () => calls.push('edit'), editImage: () => calls.push('editImage'), deleteImage: () => calls.push('deleteImage'), addImages: () => calls.push('addImages'),
  slideShow: () => calls.push('slideShow'), publish: () => calls.push('publish'), unpublish: () => calls.push('unpublish'),
};
const details = (can: Partial<CaseRights>, state = 'Published', canComment = false) =>
  ({ can: { ...none, ...can }, state, canComment }) as CaseDetails;
const shown = (d: CaseDetails, fileOpen = false) => resolveActions(caseActions, { details: d, handlers, fileOpen, atCase: true, hasSlides: false, busy: false, backName: 'List' }).map((a) => a.id).filter((id) => id !== 'back');

describe('the case actions', () => {
  it.each([
    [{}, []],
    [{ edit: true }, ['edit']],
    [{ addImages: true }, ['addImages']],
    [{ edit: true, addImages: true, publish: true }, ['edit', 'addImages', 'publish']],
    [{ edit: true, unpublish: true }, ['edit', 'unpublish']],
  ])('caseActions_can%j_shows%j', (can, expected) => {
    expect(shown(details(can))).toEqual(expected);
  });

  it('caseActions_CallerMayComment_CommentComesFirst', () => {
    expect(shown(details({ edit: true, unpublish: true }, 'Published', true))).toEqual(['comment', 'edit', 'unpublish']);
  });

  // A draft is published from the wizard, never from the case page.
  it('caseActions_DraftThatMayBePublished_NoPublishButton', () => {
    expect(shown(details({ edit: true, publish: true }, 'Draft'))).toEqual(['edit']);
  });

  // V1a: Edit follows the level: with a file open the toolbar offers "Edit image" in its place, for whoever may edit the case.
  it.each([
    [{ edit: true }, true, ['editImage', 'deleteImage']],
    [{ edit: true }, false, ['edit']],
    [{ edit: false }, true, []],
  ])('caseActions_can%j_fileOpen%j_shows%j', (can, fileOpen, expected) => {
    expect(shown(details(can), fileOpen)).toEqual(expected);
  });

  // IMGDEL1: "Delete image" only with a file open and only for whoever may edit the case (the server's remove rule); a guest or reader never sees it.
  it.each([
    [{ addImages: true }, true],
    [{}, true],
  ])('deleteImage_can%j_fileOpen%j_isNotShown', (can, fileOpen) => {
    expect(shown(details(can), fileOpen)).not.toContain('deleteImage');
  });

  it('deleteImage_NotShownWhileTheCaseIsBeingEdited', () => {
    const resolved = resolveActions(caseActions, { details: details({ edit: true }), handlers, fileOpen: true, atCase: false, hasSlides: false, busy: true, backName: 'List' });
    expect(resolved.map((a) => a.id)).not.toContain('deleteImage');
  });

  it('resolveActions_Click_RunsTheHandlerOfThatAction', () => {
    calls.length = 0;
    const [edit] = resolveActions(caseActions, { details: details({ edit: true }), handlers, fileOpen: false, atCase: true, hasSlides: false, busy: false, backName: 'List' }).filter((a) => a.id !== 'back');
    edit!.run();
    expect(calls).toEqual(['edit']);
  });
});

describe('the slide show action', () => {
  const resolved = (hasSlides: boolean, can: Partial<CaseRights> = {}, busy = false) =>
    resolveActions(caseActions, { details: details(can), handlers, fileOpen: false, atCase: true, hasSlides, busy, backName: 'List' });

  it.each([
    [true, ['slideShow']],
    [false, []],
  ])('caseActions_HasSlides%j_shows%j', (hasSlides, expected) => {
    expect(resolved(hasSlides).map((a) => a.id).filter((id) => id !== 'back')).toEqual(expected);
  });

  it('caseActions_SlideShowWhileEditingOrUploading_IsHidden', () => {
    expect(resolved(true, {}, true).some((a) => a.id === 'slideShow')).toBe(false);
  });

  it('caseActions_SlideShow_SitsInTheViewGroupAfterTheWriteActions', () => {
    const ids = resolved(true, { edit: true, unpublish: true }).map((a) => a.id);
    expect(ids).toEqual(['back', 'edit', 'slideShow', 'unpublish']);
    expect(resolved(true).find((a) => a.id === 'slideShow')?.group).toBe('view');
  });
});

describe('the fullscreen action in the image view', () => {
  const inImageView = (fileViewable: boolean) =>
    resolveActions(caseActions, { details: details({}), handlers, fileOpen: true, atCase: false, hasSlides: true, fileViewable, busy: false, backName: 'Images' }).map((a) => a.id);

  it.each([
    [true, true],
    [false, false],
  ])('caseActions_FullscreenInTheImageView_FileViewable%j_shows%j', (fileViewable, shows) => {
    expect(inImageView(fileViewable).includes('slideShow')).toBe(shows);
  });

  it('caseActions_BackButton_UsesTheArrowLeftIconNotTheUpArrow', () => {
    const [back] = resolveActions(caseActions, { details: details({}), handlers, fileOpen: false, atCase: true, hasSlides: false, busy: false, backName: 'List' });
    expect(back?.icon).toBe('arrow_back');
  });
});

describe('the unpublish action', () => {
  const ids = (atCase: boolean) =>
    resolveActions(caseActions, { details: details({ unpublish: true }), handlers, fileOpen: !atCase, atCase, hasSlides: false, busy: false, backName: 'List' }).map((a) => a.id);

  it.each([
    [true, true],
    [false, false],
  ])('caseActions_Unpublish_atCase%j_shows%j', (atCase, shows) => {
    expect(ids(atCase).includes('unpublish')).toBe(shows);
  });
});

describe('the back button', () => {
  it('caseActions_Back_IsFirstAndNamedByItsDestination', () => {
    const [back] = resolveActions(caseActions, { details: details({ edit: true }), handlers, fileOpen: false, atCase: true, hasSlides: false, busy: false, backName: 'Stains' });
    expect(back).toMatchObject({ id: 'back', group: 'nav', params: { to: 'Stains' } });
    calls.length = 0;
    back!.run();
    expect(calls).toEqual(['back']);
  });
});

describe('caseTypeKey', () => {
  it.each([
    ['biopsy', 'shell.caseType.biopsy'],
    ['secondOpinion', 'shell.caseType.secondOpinion'],
    ['Histology', null],
    ['toString', null],
    [null, null],
  ])('caseTypeKey_%s_%s', (code, expected) => {
    expect(caseTypeKey(code)).toBe(expected);
  });
});

describe('moveItem', () => {
  it.each([
    [1, 0, ['b', 'a', 'c']],
    [0, 2, ['b', 'c', 'a']],
    [2, 1, ['a', 'c', 'b']],
    [1, 1, ['a', 'b', 'c']],
    [0, 3, ['a', 'b', 'c']],
    [-1, 0, ['a', 'b', 'c']],
  ])('moveItem_from%i_to%i', (from, to, expected) => {
    const items = ['a', 'b', 'c'];
    expect(moveItem(items, from, to)).toEqual(expected);
    expect(items).toEqual(['a', 'b', 'c']);
  });
});
