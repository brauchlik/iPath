import { describe, expect, it } from 'vitest';
import { magnificationLabel } from '../../src/content/magnification';
import { galleryTiles, storedFile } from '../../src/content/documentTree';
import { imageNode } from './nodes';

describe('magnificationLabel', () => {
  it.each([
    ['40', '40x'],
    ['  20 ', '20x'],
    ['40x', '40x'],
    ['100X', '100X'],
    ['.', '.'],
    ['x', 'x'],
  ])('magnificationLabel_%j_Shows%j', (value, label) => {
    expect(magnificationLabel(value)).toBe(label);
  });

  it.each([[null], [undefined], [''], ['   ']])('magnificationLabel_%j_Nothing', (value) => {
    expect(magnificationLabel(value)).toBeNull();
  });
});

describe('storedFile', () => {
  it('storedFile_ImageWithMagnification_CarriesItToTheGalleryTile', () => {
    const node = { ...imageNode('a'), magnification: '40' };

    expect(storedFile(node)?.magnification).toBe('40');
    expect(galleryTiles([node])[0]).toMatchObject({ kind: 'image', magnification: '40' });
  });
});
