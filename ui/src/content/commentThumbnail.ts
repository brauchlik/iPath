import type { StoredFile } from './documentTree';

// VIEW1: what a comment's thumbnail shows and where its link goes (CommentThumbnail.vue; the app uses the same rules).
export type ThumbnailMode = 'image' | 'crop' | 'frame';

interface ThumbnailComment {
  id: string;
  documentId: string | null;
  viewRegion?: { x: number; y: number; width: number; height: number; thumbnail?: string | null } | null;
}

export interface CommentThumbnailPlan {
  mode: ThumbnailMode;
  // The file's own small thumbnail ('image' and 'frame'), or null when it has none or is not available.
  small: string | null;
  // The stored crop as a data address ('crop').
  crop: string | null;
  // The image page; with ?view=<commentId> when the comment has a view.
  to: string;
}

// null: no thumbnail (a comment on the case, a folder, an external slide or a file other than an image or a slide).
export function commentThumbnail(comment: ThumbnailComment, caseId: string, document: StoredFile | null): CommentThumbnailPlan | null {
  if (!document || comment.documentId !== document.id) return null;
  const kind = document.file.kind;
  if (kind !== 'Image' && kind !== 'Wsi') return null;
  const small = document.file.available ? document.file.thumbnails?.small ?? null : null;
  const view = kind === 'Wsi' ? comment.viewRegion ?? null : null;
  const path = `/cases/${encodeURIComponent(caseId)}/images/${encodeURIComponent(document.id)}`;
  if (view?.thumbnail) {
    return { mode: 'crop', small, crop: `data:image/jpeg;base64,${view.thumbnail}`, to: `${path}?view=${encodeURIComponent(comment.id)}` };
  }

  return { mode: view ? 'frame' : 'image', small, crop: null, to: view ? `${path}?view=${encodeURIComponent(comment.id)}` : path };
}
