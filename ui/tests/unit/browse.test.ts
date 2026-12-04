// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import type { DocumentNode } from '../../src/api/types';
import { filePlace, isTypingTarget, kindCounts, levelMove, listPage, swipeMove } from '../../src/content/browse';
import { externalSlideNode, fileNode, folderNode, imageNode, wsiNode } from './nodes';

const image = imageNode;
const folder = folderNode;
const slide = externalSlideNode;

// root: a, F1 [c, slide, F2 [d], e], b
const tree = [image('a'), folder('F1', [image('c'), slide('s'), folder('F2', [image('d')]), image('e')]), image('b')];

describe('levelMove', () => {
  const key = (k: string, mods: Partial<KeyboardEvent> = {}) => ({ key: k, altKey: false, ctrlKey: false, metaKey: false, shiftKey: false, ...mods });
  it.each([
    ['ArrowLeft', 'previous'],
    ['ArrowRight', 'next'],
    ['Escape', 'up'],
    ['u', 'up'],
    ['U', 'up'],
    ['ArrowUp', null],
    ['i', null],
  ])('%s → %s', (k, move) => {
    expect(levelMove(key(k))).toBe(move);
  });

  it.each(['altKey', 'ctrlKey', 'metaKey', 'shiftKey'] as const)('a key with %s is the browser\'s', (mod) => {
    expect(levelMove(key('ArrowLeft', { [mod]: true }))).toBeNull();
  });
});

describe('isTypingTarget', () => {
  it.each([
    ['<input id="t">', true],
    ['<textarea id="t"></textarea>', true],
    ['<select id="t"></select>', true],
    ['<div contenteditable="true"><span id="t">x</span></div>', true],
    ['<button id="t">x</button>', false],
    ['<a id="t" href="#">x</a>', false],
  ])('%s → %s', (html, typing) => {
    document.body.innerHTML = html;
    expect(isTypingTarget(document.getElementById('t'))).toBe(typing);
  });
});

describe('swipeMove', () => {
  it.each([
    [-120, 10, 200, 'next'],
    [120, -10, 200, 'previous'],
    [-40, 0, 200, null],
    [-120, 90, 200, null],
    [-120, 10, 1200, null],
  ])('dx %d, dy %d in %d ms → %s', (dx, dy, ms, move) => {
    expect(swipeMove(dx, dy, ms)).toBe(move);
  });
});

describe('listPage', () => {
  it.each([[1, 1], [25, 1], [26, 2], [51, 3], [0, 1]])('position %d → page %d', (position, page) => {
    expect(listPage(position, 25)).toBe(page);
  });
});

describe('filePlace', () => {
  it('finds an image at the root among the root files only', () => {
    const place = filePlace(tree, 'b');
    expect(place?.path).toEqual([]);
    expect(place?.files.map((f) => f.id)).toEqual(['a', 'b']);
    expect(place?.index).toBe(1);
  });

  it('finds an image in a folder among that folder\'s files, not those of a subfolder', () => {
    const place = filePlace(tree, 'e');
    expect(place?.path.map((f) => f.id)).toEqual(['F1']);
    expect(place?.files.map((f) => f.id)).toEqual(['c', 'e']);
    expect(place?.index).toBe(1);
  });

  it('finds a file in a subfolder', () => {
    expect(filePlace(tree, 'd')?.path.map((f) => f.id)).toEqual(['F1', 'F2']);
  });

  it('an unknown id or a folder id is no file', () => {
    expect(filePlace(tree, 'nope')).toBeNull();
    expect(filePlace(tree, 'F1')).toBeNull();
  });

  // V1a: ‹ › and the strip run across every file in gallery order, whatever its kind; folders and external slides are not files.
  it('filePlace_MixedKinds_AllFilesInGalleryOrder', () => {
    const mixed = [image('a'), wsiNode('w'), folder('F', [image('x')]), fileNode('t'), externalSlideNode('s'), wsiNode('w2', 'image/tiff')];
    const place = filePlace(mixed, 't');
    expect(place?.files.map((f) => f.id)).toEqual(['a', 'w', 't', 'w2']);
    expect(place?.index).toBe(2);
    expect(filePlace(mixed, 'w2')?.index).toBe(3);
    expect(filePlace(mixed, 'x')?.files.map((f) => f.id)).toEqual(['x']);
  });

  it('filePlace_TitleGivenByTheEditors_ReplacesTheFileName', () => {
    const place = filePlace([imageNode('a', 'Ki-67 hot spot'), fileNode('t')], 'a');
    expect(place?.files.map((f) => f.title)).toEqual(['Ki-67 hot spot', 't.txt']);
  });
});

describe('kindCounts', () => {
  it('counts a folder\'s contents by kind', () => {
    expect(kindCounts((tree[1] as DocumentNode).children)).toEqual({ images: 2, files: 0, folders: 1, slides: 1, other: 0 });
  });

  it('kindCounts_SlidesAndFiles_CountedAsFiles', () => {
    expect(kindCounts([image('a'), wsiNode('w'), fileNode('t')])).toEqual({ images: 1, files: 2, folders: 0, slides: 0, other: 0 });
  });
});
