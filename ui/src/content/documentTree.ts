import type { CaseImage, DocumentNode } from '../api/types';

// A stored file of the case as the gallery and the viewer see it (V1a): an image, a slide (Wsi) or any other file. The title
// the editors gave it replaces the file name; the description shows under the open file.
export interface StoredFile {
  id: string;
  file: CaseImage;
  title: string;
  description: string | null;
  stain: string | null;
  magnification: string | null;
}

export type GalleryTile =
  | ({ kind: 'image' | 'wsi' | 'file'; fileIndex: number } & StoredFile)
  | { kind: 'folder'; id: string; title: string; itemCount: number }
  | { kind: 'slide'; id: string; title: string | null; url: string; host: string }
  | { kind: 'other'; id: string; title: string };

const storedKinds: Readonly<Record<string, 'image' | 'wsi' | 'file'>> = { Image: 'image', Wsi: 'wsi', File: 'file' };

// The stored file behind a node, or null for a folder, an external slide or a node without its file row.
export function storedFile(node: DocumentNode): StoredFile | null {
  const file = node.kind === 'Image' ? node.image : node.kind === 'Wsi' || node.kind === 'File' ? node.file : null;
  return file ? { id: file.id, file, title: node.title ?? file.originalFileName, description: node.description, stain: node.stain, magnification: node.magnification } : null;
}

// Every stored file of one level, in gallery order: what the open file's ‹ › and the thumbnail strip run across.
export function storedFiles(nodes: readonly DocumentNode[]): StoredFile[] {
  return nodes.flatMap((node) => storedFile(node) ?? []);
}

// Every stored file of the whole tree, folders opened (a comment's thumbnail finds its document here).
export function storedFilesDeep(nodes: readonly DocumentNode[]): StoredFile[] {
  return nodes.flatMap((node) => (node.kind === 'Folder' ? storedFilesDeep(node.children) : (storedFile(node) ?? [])));
}

export interface FolderLevel {
  // The folders from the root down to the one shown; empty at the root.
  path: DocumentNode[];
  nodes: DocumentNode[];
}

export function folderFromQuery(value: unknown): string | null {
  const first = Array.isArray(value) ? value[0] : value;
  return typeof first === 'string' && first !== '' ? first : null;
}

// Depth-first search for the folder; null when no folder of the tree has that id (an image id counts as unknown too).
export function folderPath(documents: readonly DocumentNode[], folderId: string): DocumentNode[] | null {
  for (const node of documents) {
    if (node.kind !== 'Folder') continue;
    if (node.id === folderId) return [node];
    const below = folderPath(node.children, folderId);
    if (below) return [node, ...below];
  }

  return null;
}

// The level to show for the address: the folder's contents, or the root when there is no folder or it is unknown.
export function folderLevel(documents: readonly DocumentNode[], folderId: string | null): FolderLevel & { known: boolean } {
  const path = folderId ? folderPath(documents, folderId) : [];
  if (!path) {
    return { path: [], nodes: [...documents], known: false };
  }

  const last = path.at(-1);
  return { path, nodes: last ? last.children : [...documents], known: true };
}

export function galleryTiles(nodes: readonly DocumentNode[]): GalleryTile[] {
  let fileIndex = 0;
  return nodes.map((node): GalleryTile => {
    const stored = storedFile(node);
    const kind = storedKinds[node.kind];
    if (stored && kind) {
      return { kind, ...stored, fileIndex: fileIndex++ };
    }

    if (node.kind === 'Folder') {
      return { kind: 'folder', id: node.id, title: node.title ?? '', itemCount: node.children.length };
    }

    if (node.kind === 'ExternalSlide' && node.externalSlide) {
      return { kind: 'slide', id: node.id, title: node.title, url: node.externalSlide.url, host: node.externalSlide.host };
    }

    return { kind: 'other', id: node.id, title: node.title ?? node.kind };
  });
}

export interface Crumb {
  folderId: string | null;
  title: string;
}

export function breadcrumb(caseTitle: string, path: readonly DocumentNode[]): Crumb[] {
  return [{ folderId: null, title: caseTitle }, ...path.map((f) => ({ folderId: f.id, title: f.title ?? '' }))];
}
