import type { CaseDetails } from '../api/types';
import type { ActionDeclaration } from './actions';

// The case page's part of the action declarations. The page implements the handlers; the declarations say who may use
// each action and where it sits in the toolbar.
export interface CaseActionHandlers {
  back: () => void;
  comment: () => void;
  edit: () => void;
  editImage: () => void;
  deleteImage: () => void;
  addImages: () => void;
  slideShow: () => void;
  publish: () => void;
  unpublish: () => void;
  startRoom?: () => void;
  tasks?: () => void;
}

export interface CaseActionContext {
  details: CaseDetails;
  handlers: CaseActionHandlers;
  // A file is open in the images section: Edit then edits that file's title and description ("Edit image"), not the case.
  fileOpen: boolean;
  // The page shows the case itself (its gallery's root), not a folder or an image: Unpublish belongs to the case only.
  atCase: boolean;
  // The case has at least one file the viewer can show: the slide show has something to run over.
  hasSlides: boolean;
  // The open file has a viewer (Fullscreen opens the focus view on it); false hides Fullscreen while that file is open. Absent: true.
  fileViewable?: boolean;
  // The case's edit form or the uploader is open: the slide show waits.
  busy: boolean;
  // Where the back button leads, in words (the list, the images, a parent folder, the case).
  backName: string;
  // CR1: the case is Published and visible, so a room may start on it (absent: no).
  canStartRoom?: boolean;
  // REVIEW2: the caller manages tasks on this case (moderator of the group, system admin): the Tasks button opens the task dialog.
  canTasks?: boolean;
}

export type CaseActionId = 'back' | 'comment' | 'edit' | 'editImage' | 'deleteImage' | 'addImages' | 'slideShow' | 'publish' | 'unpublish' | 'startRoom' | 'tasks';

export const caseActions: readonly (ActionDeclaration<CaseActionContext> & { id: CaseActionId })[] = [
  // UI P3.1 item 11: first in the toolbar, named by its destination; the same move as the up arrow and the key u.
  {
    id: 'back', icon: 'arrow_back', teaserKey: 'shell.caseActions.teaser.back', labelKey: 'shell.caseActions.back',
    group: 'nav', params: (c) => ({ to: c.backName }), required: () => true, run: (c) => c.handlers.back(),
  },
  {
    id: 'comment', icon: 'comment', teaserKey: 'shell.caseActions.teaser.comment', labelKey: 'shell.caseActions.comment',
    group: 'write', primary: true, required: (c) => c.details.canComment, run: (c) => c.handlers.comment(),
  },
  {
    id: 'edit', icon: 'edit', teaserKey: 'shell.caseActions.teaser.edit', labelKey: 'shell.caseActions.edit',
    group: 'write', required: (c) => c.details.can.edit && !c.fileOpen, run: (c) => c.handlers.edit(),
  },
  {
    id: 'editImage', icon: 'edit', teaserKey: 'shell.caseActions.teaser.editImage', labelKey: 'shell.caseActions.editImage',
    group: 'write', required: (c) => c.details.can.edit && c.fileOpen, run: (c) => c.handlers.editImage(),
  },
  // IMGDEL1: the same rule as the server's remove (the case is open to the caller's edits); asks first, no undo.
  {
    id: 'deleteImage', icon: 'delete', teaserKey: 'shell.caseActions.teaser.deleteImage', labelKey: 'shell.caseActions.deleteImage',
    group: 'write', required: (c) => c.details.can.edit && c.fileOpen && !c.busy, run: (c) => c.handlers.deleteImage(),
  },
  {
    id: 'addImages', icon: 'add_photo_alternate', teaserKey: 'shell.caseActions.teaser.addImages', labelKey: 'shell.caseActions.addImages',
    group: 'write', required: (c) => c.details.can.addImages, run: (c) => c.handlers.addImages(),
  },
  // Mockup 09: the view group, for everyone who can see the case; runs over all viewable files from the first one.
  {
    id: 'slideShow', icon: 'fullscreen', teaserKey: 'shell.caseActions.teaser.slideShow', labelKey: 'shell.caseActions.slideShow',
    group: 'view', required: (c) => c.hasSlides && !c.busy && (!c.fileOpen || c.fileViewable !== false), run: (c) => c.handlers.slideShow(),
  },
  // D1: whoever may edit publishes and unpublishes at any time; a draft is published from the wizard.
  {
    id: 'publish', icon: 'publish', teaserKey: 'shell.caseActions.teaser.publish', labelKey: 'shell.caseActions.publish',
    group: 'manage', required: (c) => c.details.can.publish && c.details.state !== 'Draft', run: (c) => c.handlers.publish(),
  },
  {
    id: 'unpublish', icon: 'visibility_off', teaserKey: 'shell.caseActions.teaser.unpublish', labelKey: 'shell.caseActions.unpublish',
    group: 'manage', required: (c) => c.details.can.unpublish && c.atCase, run: (c) => c.handlers.unpublish(),
  },
  {
    id: 'startRoom', icon: 'co_present', teaserKey: 'shell.caseActions.teaser.startRoom', labelKey: 'shell.caseActions.startRoom',
    group: 'view', required: (c) => c.canStartRoom === true && c.atCase, run: (c) => c.handlers.startRoom?.(),
  },
  // REVIEW2 (R12): the task state and its actions for moderators and admins; the assignee's banner stays on the page for the assignee.
  {
    id: 'tasks', icon: 'assignment', teaserKey: 'shell.caseActions.teaser.tasks', labelKey: 'shell.caseActions.tasks',
    group: 'manage', admin: true, required: (c) => c.canTasks === true, run: (c) => c.handlers.tasks?.(),
  },
];
