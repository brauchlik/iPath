import type { CommentType } from '../api/types';

// K1a (principles §16). The server decides who may write which type and checks it again on every post; this only shapes the form.
// On an image there is only a Note and no choice. On the case the select offers what the server listed as writable for the viewer
// (and switched on for the group); with one choice there is no select.
export const caseCommentTypes: readonly CommentType[] = ['Comment', 'FinalAssessment', 'FollowUp'];

export const commentTypeKeys: Readonly<Record<CommentType, string>> = {
  Note: 'shell.commentType.Note',
  Comment: 'shell.commentType.Comment',
  FinalAssessment: 'shell.commentType.FinalAssessment',
  FollowUp: 'shell.commentType.FollowUp',
};

export function offeredTypes(writable: readonly CommentType[] | undefined, onImage: boolean): readonly CommentType[] {
  if (onImage) return [];
  return caseCommentTypes.filter((type) => writable?.includes(type));
}

export const showsTypeSelect = (offered: readonly CommentType[]) => offered.length > 1;

// The type a new comment starts with: Comment when it is offered, else the first offered one; null: send no type (the server's default).
export function defaultType(offered: readonly CommentType[]): CommentType | null {
  if (offered.length === 0) return null;
  return offered.includes('Comment') ? 'Comment' : (offered[0] ?? null);
}

// Comment (the default) and Note carry no label; the other two do. A removed comment has no type at all.
export const labelledType = (type: CommentType | null): type is 'FinalAssessment' | 'FollowUp' => type === 'FinalAssessment' || type === 'FollowUp';

// K1c: whether the box offers the morphology picker for a type (the server lists the writable types whose field is on); never on an image.
export function morphologyOn(types: readonly CommentType[] | undefined, type: CommentType | null, onImage: boolean): boolean {
  return !onImage && type !== null && (types?.includes(type) ?? false);
}
