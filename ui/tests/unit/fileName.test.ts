import { describe, expect, it } from 'vitest';
import { shortFileName, splitName, stripName } from '../../src/content/fileName';

describe('shortFileName', () => {
  it.each([
    ['B26-04711_A3_p120_20x.jpg', 'B26-04711', 'A3_p120_20x'],
    ['b26-04711-A3.PNG', 'B26-04711', 'A3'],
    ['ER A3.tif', 'B26-04711', 'ER A3'],
    ['B26-04711_A3.v2.final.jpg', 'B26-04711', 'A3.v2.final'],
    ['report.pdf', 'B26-04711', 'report.pdf'],
    ['B26-04711_A3.jpg', null, 'B26-04711_A3'],
    ['B26-04711.jpg', 'B26-04711', 'B26-04711.jpg'],
    ['B26-04711_.jpg', 'B26-04711', 'B26-04711_.jpg'],
    ['.jpg', 'B26-04711', '.jpg'],
  ])('%s with %s becomes %s', (name, accession, expected) => {
    expect(shortFileName(name, accession)).toBe(expected);
  });

  it('keeps a very long name whole for the clamp to cut', () => {
    const long = `B26-04711_${'x'.repeat(300)}.jpg`;
    expect(shortFileName(long, 'B26-04711')).toBe('x'.repeat(300));
  });
});

describe('stripName', () => {
  it('prefers the stain, else the shortened name', () => {
    expect(stripName({ stain: 'p120', title: 'B26-04711_A3_p120_20x.jpg' }, 'B26-04711')).toBe('p120');
    expect(stripName({ stain: null, title: 'B26-04711_A3_p120_20x.jpg' }, 'B26-04711')).toBe('A3_p120_20x');
  });
});

// MOB7: the stem may shrink on one line, the extension stays.
describe('splitName', () => {
  it.each([
    ['B26-04711_A3_p120_20x.jpg', 'B26-04711_A3_p120_20x', '.jpg'],
    ['slide.ome.tiff', 'slide.ome', '.tiff'],
    ['archive.dzi.zip', 'archive.dzi', '.zip'],
    ['noextension', 'noextension', ''],
    ['.hidden', '.hidden', ''],
    ['trailing.', 'trailing.', ''],
    ['a.b c', 'a.b c', ''],
    ['name.averyveryextension', 'name.averyveryextension', ''],
    ['', '', ''],
  ])('splitName_%s', (name, stem, ext) => {
    expect(splitName(name)).toEqual({ stem, ext });
    expect(`${stem}${ext}`).toBe(name);
  });
});
