import type { RouteLocationRaw } from 'vue-router';
import type { LevelMove } from './browse';

// One page, three levels (UI P3): the case (the gallery's root), a folder, an image. ‹ ↑ › follow the level, and the
// keys and the swipe use the same targets.
export type CaseLevel = 'case' | 'folder' | 'image';

export interface LevelInput {
  caseId: string;
  groupId: string;
  // The folder the gallery shows (null at the root) and the one above it; for an image, the folder that holds it.
  folderId: string | null;
  parentFolderId: string | null;
  // The list as the user left it (search, chips, sort, page), when they came from there; else the page that holds the case.
  listQuery: Record<string, string> | null;
  imageId: string | null;
  // The case's neighbours in its group's list and the page of the list that holds it; null: unknown (the API said 404).
  caseNeighbours: { previousId: string | null; nextId: string | null; listPage: number } | null;
  // The image's neighbours in its folder.
  imageNeighbours: { previousId: string | null; nextId: string | null } | null;
}

export interface LevelNav {
  level: CaseLevel;
  previous: RouteLocationRaw | null;
  up: RouteLocationRaw;
  next: RouteLocationRaw | null;
  // false: the level offers no neighbours at all (the API answered 404), so only Up is shown.
  steps: boolean;
  // Steps on the image level replace the address (Back leaves the images); everywhere else they are pages of their own.
  replace: boolean;
  hint: { key: string; target: 'list' | 'folder' | 'images' };
}

export const levelOf = (input: Pick<LevelInput, 'folderId' | 'imageId'>): CaseLevel =>
  input.imageId ? 'image' : input.folderId ? 'folder' : 'case';

const casePath = (caseId: string) => `/cases/${caseId}`;

export function levelNav(input: LevelInput): LevelNav {
  const level = levelOf(input);
  if (level === 'image') {
    const image = (id: string | null) => (id ? `${casePath(input.caseId)}/images/${id}` : null);
    return {
      level,
      previous: image(input.imageNeighbours?.previousId ?? null),
      next: image(input.imageNeighbours?.nextId ?? null),
      up: { path: casePath(input.caseId), query: { ...(input.folderId ? { folder: input.folderId } : {}), image: input.imageId! } },
      steps: true,
      replace: true,
      hint: { key: 'shell.browse.hint.image', target: input.folderId ? 'folder' : 'images' },
    };
  }

  if (level === 'folder') {
    return {
      level,
      previous: null,
      next: null,
      up: { path: casePath(input.caseId), query: input.parentFolderId ? { folder: input.parentFolderId } : {} },
      steps: true,
      replace: false,
      hint: { key: 'shell.browse.hint.folder', target: input.parentFolderId ? 'folder' : 'images' },
    };
  }

  const around = input.caseNeighbours;
  const page = around?.listPage ?? 1;
  return {
    level,
    previous: around?.previousId ? casePath(around.previousId) : null,
    next: around?.nextId ? casePath(around.nextId) : null,
    up: { path: `/groups/${input.groupId}`, query: { ...(input.listQuery ?? (page > 1 ? { page: String(page) } : {})), case: input.caseId } },
    steps: around !== null,
    replace: false,
    hint: { key: 'shell.browse.hint.case', target: 'list' },
  };
}

export function moveTarget(nav: LevelNav, move: LevelMove): RouteLocationRaw | null {
  if (move === 'up') return nav.up;
  if (!nav.steps) return null;
  return move === 'previous' ? nav.previous : nav.next;
}

// Where the back button leads (UI P3.1, 11), the same place as Up: an image goes back to its case, a folder to the images
// (or to the parent folder, by its name), the case to the list.
export type BackDestination = 'case' | 'images' | 'list' | { folder: string };

export function backDestination(level: CaseLevel, parentFolderTitle: string | null): BackDestination {
  if (level === 'image') return 'case';
  if (level === 'folder') return parentFolderTitle ? { folder: parentFolderTitle } : 'images';
  return 'list';
}
