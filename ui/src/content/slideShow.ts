import type { DocumentNode } from '../api/types';
import { storedFile, type StoredFile } from './documentTree';
import { hasViewer } from './slideSource';

// One step of the slide show: a file the viewer can show, and the title of the folder it sits in (null at the root).
export interface SlideStep {
  file: StoredFile;
  folder: string | null;
}

// Every viewable file of the case in gallery order, folders included: a folder's files come where the folder sits.
export function slideShowSteps(nodes: readonly DocumentNode[], folder: string | null = null): SlideStep[] {
  return nodes.flatMap((node) => {
    if (node.kind === 'Folder') return slideShowSteps(node.children, node.title || null);
    const file = storedFile(node);
    return file && hasViewer(file.file) ? [{ file, folder }] : [];
  });
}

// The place the top bar shows, for example "Stains · 2 / 4"; the root level and a folder without a title are named by rootLabel.
export const slidePlace = (step: SlideStep, index: number, total: number, rootLabel: string): { folder: string; n: number; total: number } =>
  ({ folder: step.folder || rootLabel, n: index + 1, total });
