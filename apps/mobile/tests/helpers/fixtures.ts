import type { CaseComment, CaseDetails, CaseImage, DocumentNode, Person } from '@ui/api/types';
import type { SyncCase } from '../../src/offline/types';

export const person = (userId: string, userName: string): Person => ({ userId, userName, city: null });
export const me = person('user-me', 'Test Person');
export const other = person('user-other', 'Dr. Example');

export function image(id: string): CaseImage {
  return {
    id, position: 0, originalFileName: `${id}.png`, contentType: 'image/png', size: 1234, original: `/api/images/${id}`,
    thumbnails: { small: `/api/images/${id}/thumbnails/small`, medium: `/api/images/${id}/thumbnails/medium`, large: `/api/images/${id}/thumbnails/large` },
    available: true, kind: 'Image', download: `/api/files/${id}`,
  };
}

// A document of the case's tree: an Image (its `image`), a slide (Wsi, its `file`) or a plain File.
export function documentNode(id: string, kind: 'Image' | 'Wsi' | 'File'): DocumentNode {
  const record = { ...image(id), kind };
  return { id, kind, title: `Document ${id}`, description: null, stain: null, magnification: null, image: kind === 'Image' ? record : null, file: kind === 'Image' ? null : record, children: [], externalSlide: null };
}

export function comment(id: string, text: string, postedOn: string, author: Person = other, removed = false): CaseComment {
  return {
    id, author, text: removed ? '' : text, postedOn, documentId: null, locked: true, canEdit: false, editableUntil: null, canLock: false,
    type: removed ? null : 'Note', removed, removedBy: removed ? 'Author' : null, canDelete: false,
  };
}

export function syncCase(id: string, overrides: Partial<SyncCase> = {}): SyncCase {
  const base: SyncCase = {
    id, groupId: 'group-a', groupName: 'Synthetic group A', communityId: 'community-1', communityName: 'Synthetic community', title: `Case ${id}`, subtitle: null,
    accessionNo: null, description: `Description of ${id}`, descriptionFormat: 'Plain', caseType: null, bodySiteCode: null, legacyType: null, state: 'Published',
    removalReason: null, enteredOn: '2026-11-20T10:00:00Z', publishedOn: '2026-11-20T10:00:00Z', owner: other, images: [image(`${id}-img`)], comments: [], commentCount: 0,
    commentsHidden: false, blindOpinions: false, hiddenOpinionCount: 0, canRevealOpinions: false, canComment: true, coverImageId: null, documents: [], version: 1,
    can: { edit: false, addImages: false, publish: false, unpublish: false, discard: false, changeBlindOpinions: false }, groupBlindOpinions: 'Never',
  };
  return { ...base, ...overrides };
}

export const asDetails = (c: SyncCase): CaseDetails => ({ ...c, writableCommentTypes: [] }) as CaseDetails;
