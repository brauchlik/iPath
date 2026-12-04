import { describe, expect, it } from 'vitest';
import type { DocumentNode } from '../../src/api/types';
import { externalSlideNode, fileNode, folderNode, imageNode, wsiNode } from './nodes';
import { slidePlace, slideShowSteps } from '../../src/content/slideShow';

const folder = (id: string, title: string, children: DocumentNode[]): DocumentNode => ({ ...folderNode(id, children), title });

// a, F1 "Levels" [b, F2 "Stains" [c, d], e], f
const tree: DocumentNode[] = [
  imageNode('a'),
  folder('F1', 'Levels', [imageNode('b'), folder('F2', 'Stains', [imageNode('c'), wsiNode('d')]), imageNode('e')]),
  imageNode('f'),
];

describe('slideShowSteps', () => {
  it('slideShowSteps_FoldersInTheTree_StepsIntoAFolderWhereItSits', () => {
    expect(slideShowSteps(tree).map((s) => s.file.id)).toEqual(['a', 'b', 'c', 'd', 'e', 'f']);
  });

  it('slideShowSteps_AFile_KnowsItsFolder', () => {
    expect(slideShowSteps(tree).map((s) => s.folder)).toEqual([null, 'Levels', 'Stains', 'Stains', 'Levels', null]);
  });

  it('slideShowSteps_FilesWithoutViewerAndExternalSlides_AreLeftOut', () => {
    const mixed = [imageNode('a'), fileNode('x'), externalSlideNode('s'), folder('F', 'Empty', [fileNode('y')]), imageNode('b')];
    expect(slideShowSteps(mixed).map((s) => s.file.id)).toEqual(['a', 'b']);
  });

  it('slideShowSteps_NoFiles_IsEmpty', () => {
    expect(slideShowSteps([])).toEqual([]);
  });
});

describe('slideShowSteps untitled folders', () => {
  it('slideShowSteps_FolderWithoutTitle_FallsBackToTheRootLabelInThePlace', () => {
    const untitled = [{ ...folderNode('F', [imageNode('a')]), title: null }, { ...folderNode('G', [imageNode('b')]), title: '' }];
    const found = slideShowSteps(untitled);
    expect(found.map((s) => s.folder)).toEqual([null, null]);
    expect(slidePlace(found[0]!, 0, 2, 'Images')).toEqual({ folder: 'Images', n: 1, total: 2 });
  });
});

describe('slidePlace', () => {
  const steps = slideShowSteps(tree);

  it.each([
    [2, 'Stains', 3, 6],
    [0, 'All images', 1, 6],
  ])('slidePlace_Index%i_Names%s', (i, folderName, n, total) => {
    expect(slidePlace(steps[i]!, i, steps.length, 'All images')).toEqual({ folder: folderName, n, total });
  });
});
