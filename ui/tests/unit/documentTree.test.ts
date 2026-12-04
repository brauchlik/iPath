import { describe, expect, it } from 'vitest';
import type { DocumentNode } from '../../src/api/types';
import { externalSlideNode, fileNode, folderNode, imageNode, wsiNode } from './nodes';
import { breadcrumb, folderFromQuery, folderLevel, folderPath, galleryTiles } from '../../src/content/documentTree';

const image = (id: string): DocumentNode => imageNode(id);

function folder(id: string, title: string, children: DocumentNode[], description: string | null = null): DocumentNode {
  return { ...folderNode(id, children, description), title };
}

// root: a, b, F1 [c, F2 [d]], e (as seed-dev's sample with a folder and a subfolder, plus an image after the folder)
const tree: DocumentNode[] = [
  image('a'),
  image('b'),
  folder('F1', 'Levels', [image('c'), folder('F2', 'Stains', [image('d')])], 'Synthetic folder.'),
  image('e'),
];

describe('folderFromQuery', () => {
  it.each([
    [undefined, null],
    ['', null],
    ['F1', 'F1'],
    [['F2', 'F1'], 'F2'],
    [[null], null],
  ])('folderFromQuery_%j_%j', (value, expected) => {
    expect(folderFromQuery(value)).toBe(expected);
  });
});

describe('folderPath', () => {
  it.each([
    ['F1', ['F1']],
    ['F2', ['F1', 'F2']],
    ['nope', null],
    ['a', null],
  ])('folderPath_%s_%j', (id, expected) => {
    expect(folderPath(tree, id)?.map((f) => f.id) ?? null).toEqual(expected);
  });
});

describe('folderLevel', () => {
  it('folderLevel_NoFolder_RootInOrder', () => {
    const level = folderLevel(tree, null);
    expect(level).toMatchObject({ known: true, path: [] });
    expect(level.nodes.map((n) => n.id)).toEqual(['a', 'b', 'F1', 'e']);
  });

  it('folderLevel_Subfolder_ItsContents', () => {
    const level = folderLevel(tree, 'F2');
    expect(level.known).toBe(true);
    expect(level.nodes.map((n) => n.id)).toEqual(['d']);
  });

  it.each(['unknown-id', 'a'])('folderLevel_Unknown_%s_FallsBackToRoot', (id) => {
    const level = folderLevel(tree, id);
    expect(level.known).toBe(false);
    expect(level.path).toEqual([]);
    expect(level.nodes.map((n) => n.id)).toEqual(['a', 'b', 'F1', 'e']);
  });
});

describe('breadcrumb', () => {
  it.each([
    [null, [[null, 'Sample 3']]],
    ['F1', [[null, 'Sample 3'], ['F1', 'Levels']]],
    ['F2', [[null, 'Sample 3'], ['F1', 'Levels'], ['F2', 'Stains']]],
  ])('breadcrumb_%s_CaseThenFolders', (id, expected) => {
    const crumbs = breadcrumb('Sample 3', folderLevel(tree, id).path);
    expect(crumbs.map((c) => [c.folderId, c.title])).toEqual(expected);
  });
});

describe('galleryTiles', () => {
  it('galleryTiles_Root_ImagesAndFoldersInOrderWithImageIndexAndItemCount', () => {
    expect(galleryTiles(tree).map((t) => (t.kind === 'image' ? [t.kind, t.id, t.fileIndex] : t.kind === 'folder' ? [t.kind, t.id, t.itemCount] : [t.kind]))).toEqual([
      ['image', 'a', 0],
      ['image', 'b', 1],
      ['folder', 'F1', 2],
      ['image', 'e', 2],
    ]);
  });

  it('galleryTiles_UnknownKind_PlainEntryWithTitleOrKind', () => {
    const tiles = galleryTiles([
      { id: 'x', kind: 'Textslide', title: null, description: null, stain: null, magnification: null, image: null, file: null, children: [], externalSlide: null },
      { id: 'y', kind: 'File', title: 'Report', description: null, stain: null, magnification: null, image: null, file: null, children: [], externalSlide: null },
    ]);
    expect(tiles).toEqual([{ kind: 'other', id: 'x', title: 'Textslide' }, { kind: 'other', id: 'y', title: 'Report' }]);
  });

  it('galleryTiles_ExternalSlide_SlideTileWithHostAndAddress', () => {
    const tiles = galleryTiles([
      { id: 's', kind: 'ExternalSlide', title: null, description: null, stain: null, magnification: null, image: null, file: null, children: [],
        externalSlide: { url: 'https://slides.example.org/view?id=1', host: 'slides.example.org' } },
    ]);
    expect(tiles).toEqual([{ kind: 'slide', id: 's', title: null, url: 'https://slides.example.org/view?id=1', host: 'slides.example.org' }]);
  });
});

// V1a (F1 part 2): every file of the level is a tile; the kind says what the tile shows.
describe('galleryTiles_AllFiles', () => {
  const mixed = [imageNode('a'), wsiNode('w', 'application/zip', 'Block A'), fileNode('t'), folderNode('F', []), externalSlideNode('s')];

  it('galleryTiles_ImagesSlidesAndFiles_OneKindEachWithTheirFileIndex', () => {
    expect(galleryTiles(mixed).map((t) => ('fileIndex' in t ? [t.kind, t.id, t.fileIndex] : [t.kind, t.id]))).toEqual([
      ['image', 'a', 0], ['wsi', 'w', 1], ['file', 't', 2], ['folder', 'F'], ['slide', 's'],
    ]);
  });

  it('galleryTiles_TitleGiven_ReplacesTheFileNameInTheTile', () => {
    const [, wsi, file] = galleryTiles(mixed);
    expect([wsi, file].map((t) => (t && 'title' in t ? t.title : null))).toEqual(['Block A', 't.txt']);
  });

  it('galleryTiles_WsiAndImageHaveThumbnailsAndAPlainFileHasNone', () => {
    const tiles = galleryTiles(mixed).flatMap((t) => ('file' in t ? [t] : []));
    expect(tiles.map((t) => [t.kind, t.file.thumbnails !== null])).toEqual([['image', true], ['wsi', true], ['file', false]]);
  });
});
