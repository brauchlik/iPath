import type { DocumentNode } from '../api/types';
import { storedFiles, type StoredFile } from './documentTree';

// Previous / Up / Next on every level (the maintainer's finding 8): one rule, the neighbour on this level. These are the pure
// parts; useLevelKeys wires them to the window and the touch screen.
export type LevelMove = 'previous' | 'next' | 'up';

// Never while typing: a field, a list box, an editable element, or a key with a modifier (browser shortcuts).
export function isTypingTarget(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false;
  if (target.isContentEditable) return true;
  return target.closest('input, textarea, select, [contenteditable=""], [contenteditable="true"]') !== null;
}

export function levelMove(event: Pick<KeyboardEvent, 'key' | 'altKey' | 'ctrlKey' | 'metaKey' | 'shiftKey'>): LevelMove | null {
  if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return null;
  switch (event.key) {
    case 'ArrowLeft':
      return 'previous';
    case 'ArrowRight':
      return 'next';
    case 'Escape':
    case 'u':
    case 'U':
      return 'up';
    default:
      return null;
  }
}

// A swipe is a quick, mostly horizontal stroke: left (finger moves left) shows the next, right the previous.
export function swipeMove(dx: number, dy: number, ms: number): 'previous' | 'next' | null {
  if (ms > 800 || Math.abs(dx) < 60 || Math.abs(dx) < 2 * Math.abs(dy)) return null;
  return dx < 0 ? 'next' : 'previous';
}

// The page of the list that holds the case at this 1-based position (the neighbours' answer).
export function listPage(position: number, pageSize: number): number {
  return Math.max(1, Math.ceil(position / pageSize));
}

export interface FilePlace {
  // The folders from the root down to the one that holds the file; empty at the root.
  path: DocumentNode[];
  files: StoredFile[];
  index: number;
}

// Where a file sits (V1a: an image, a slide or any other file): its folder (the level the file view steps through) and its
// place among all the stored files of that folder.
export function filePlace(documents: readonly DocumentNode[], fileId: string): FilePlace | null {
  const search = (nodes: readonly DocumentNode[], path: DocumentNode[]): FilePlace | null => {
    const files = storedFiles(nodes);
    const index = files.findIndex((file) => file.id === fileId);
    if (index >= 0) return { path, files, index };
    for (const node of nodes) {
      if (node.kind !== 'Folder') continue;
      const found = search(node.children, [...path, node]);
      if (found) return found;
    }

    return null;
  };
  return search(documents, []);
}

export interface KindCounts {
  images: number;
  files: number;
  folders: number;
  slides: number;
  other: number;
}

export function kindCounts(nodes: readonly DocumentNode[]): KindCounts {
  const counts: KindCounts = { images: 0, files: 0, folders: 0, slides: 0, other: 0 };
  for (const node of nodes) {
    if (node.kind === 'Image') counts.images++;
    else if (node.kind === 'Wsi' || node.kind === 'File') counts.files++;
    else if (node.kind === 'Folder') counts.folders++;
    else if (node.kind === 'ExternalSlide') counts.slides++;
    else counts.other++;
  }

  return counts;
}
