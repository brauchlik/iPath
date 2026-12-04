// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { hasViewer, slideSource, viewerKind } from '../../src/content/slideSource';
import { configureTransport } from '../../src/api/transport';
import { storedImage } from './nodes';

// V1a: what the file view does with each kind of stored file.
describe('viewerKind', () => {
  it.each([
    [storedImage('a'), 'image'],
    [storedImage('a', 'Image', 'image/tiff'), 'image'],
    [storedImage('w', 'Wsi', 'application/zip'), 'dzi'],
    [storedImage('w', 'Wsi', 'image/tiff'), 'tiff'],
    [storedImage('f', 'File', 'application/octet-stream'), 'download'],
    [storedImage('f', 'File', 'application/pdf'), 'download'],
    [{ ...storedImage('a'), available: false }, 'unavailable'],
    [{ ...storedImage('w', 'Wsi'), available: false }, 'unavailable'],
  ])('viewerKind_%#_%s', (file, expected) => {
    expect(viewerKind(file)).toBe(expected);
  });

  it('hasViewer_OnlyImagesAndSlides', () => {
    expect([storedImage('a'), storedImage('w', 'Wsi'), storedImage('f', 'File')].map(hasViewer)).toEqual([true, true, false]);
  });
});

describe('slideSource', () => {
  it('slideSource_ImageTheBrowserShows_ItsOriginalByPathOnly', () => {
    expect(slideSource(storedImage('a'))).toEqual({ kind: 'image', url: '/api/images/a' });
  });

  it('slideSource_ImageTheBrowserCannotShow_TheLargeThumbnail', () => {
    expect(slideSource(storedImage('a', 'Image', 'image/tiff'))).toEqual({ kind: 'image', url: '/l/a' });
  });

  it('slideSource_DziZip_TheDescriptorOfTheFile', () => {
    expect(slideSource(storedImage('w', 'Wsi', 'application/zip'))).toEqual({ kind: 'dzi', url: '/api/files/w/dzi' });
  });

  it('slideSource_PyramidTiff_TheStoredFileItself', () => {
    expect(slideSource(storedImage('w', 'Wsi', 'image/tiff'))).toEqual({ kind: 'tiff', url: '/api/files/w' });
  });

  it('slideSource_PlainFile_None', () => {
    expect(slideSource(storedImage('f', 'File'))).toBeNull();
  });
});

// MOB7: in the app (token) a server address must be the paired server's own; a foreign one is a picture the app cannot show and never requests.
describe('slideSource in the app', () => {
  const app = () => configureTransport({ baseUrl: 'https://ipath.test', bearer: true, headers: () => ({ Authorization: 'Bearer t' }) });
  afterEach(() => configureTransport({}));

  it('slideSource_TheServersOwnAbsoluteAddress_IsItsPath', () => {
    app();
    expect(slideSource(storedImage('a'))).toEqual({ kind: 'image', url: '/api/images/a' });
    expect(slideSource(storedImage('w', 'Wsi'))).toEqual({ kind: 'dzi', url: '/api/files/w/dzi' });
    expect(slideSource(storedImage('w', 'Wsi', 'image/tiff'))).toEqual({ kind: 'tiff', url: '/api/files/w' });
  });

  it('slideSource_AForeignHost_IsUnavailableAndHasNoSource', () => {
    app();
    const foreign = { ...storedImage('a'), original: 'https://evil.example.net/api/images/a' };
    expect(viewerKind(foreign)).toBe('unavailable');
    expect(slideSource(foreign)).toBeNull();
    expect(hasViewer(foreign)).toBe(false);
    const slide = { ...storedImage('w', 'Wsi'), download: 'https://evil.example.net/api/files/w' };
    expect(slideSource(slide)).toBeNull();
  });

  it('slideSource_TheWebUi_KeepsTakingEveryAddressAsItsPath', () => {
    configureTransport({});
    expect(slideSource({ ...storedImage('a'), original: 'https://elsewhere.example.net/api/images/a' })).toEqual({ kind: 'image', url: '/api/images/a' });
  });
});
