import { describe, expect, it } from 'vitest';
import { captureView, MAX_THUMBNAIL_CHARS, imageRectFromRegion, regionFromImageRect, regionToOpen, thumbnailFromCanvas, THUMBNAIL_SIDE, validRegion } from '../../src/content/viewRegion';

// VIEW1: the visible area as fractions of the image. OpenSeadragon's viewport units are fractions of the image's WIDTH, so a rectangle in viewport
// units is turned into image pixels by multiplying with the content width (both axes), exactly what viewportToImageRectangle does for one tiled image.
const viewportToImage = (rect: { x: number; y: number; width: number; height: number }, size: { x: number; y: number }) =>
  ({ x: rect.x * size.x, y: rect.y * size.x, width: rect.width * size.x, height: rect.height * size.x });

describe('region conversion', () => {
  it.each([
    ['2:1 (wide)', { x: 20000, y: 10000 }, { x: 0.25, y: 0.1, width: 0.5, height: 0.25 }],
    ['1:3 (tall)', { x: 10000, y: 30000 }, { x: 0.1, y: 0.4, width: 0.2, height: 0.3 }],
  ])('regionFromImageRect_%s_ThenBack_GivesTheSameRectangle', (_name, size, region) => {
    const rect = imageRectFromRegion(region, size);

    const back = regionFromImageRect(rect, size);

    expect(back).not.toBeNull();
    expect(back!.x).toBeCloseTo(region.x, 12);
    expect(back!.y).toBeCloseTo(region.y, 12);
    expect(back!.width).toBeCloseTo(region.width, 12);
    expect(back!.height).toBeCloseTo(region.height, 12);
  });

  it('aspect2to1_ViewportBoundsInViewportUnits_AreFractionsOfTheImage', () => {
    const size = { x: 20000, y: 10000 };
    // The image is 1 wide and 0.5 high in viewport units; a window showing its right half, full height.
    const bounds = { x: 0.5, y: 0, width: 0.5, height: 0.5 };

    const region = regionFromImageRect(viewportToImage(bounds, size), size);

    expect(region).toEqual({ x: 0.5, y: 0, width: 0.5, height: 1 });
  });

  it('aspect1to3_ViewportBoundsInViewportUnits_AreFractionsOfTheImage', () => {
    const size = { x: 10000, y: 30000 };
    // The image is 1 wide and 3 high in viewport units; a window on its top third.
    const bounds = { x: 0, y: 0, width: 1, height: 1 };

    const region = regionFromImageRect(viewportToImage(bounds, size), size);

    expect(region!.x).toBe(0);
    expect(region!.width).toBe(1);
    expect(region!.height).toBeCloseTo(1 / 3, 12);
  });

  it('windowLargerThanTheImage_IsClippedToTheImage', () => {
    const size = { x: 4000, y: 2000 };

    const region = regionFromImageRect({ x: -1000, y: -500, width: 8000, height: 4000 }, size);

    expect(region).toEqual({ x: 0, y: 0, width: 1, height: 1 });
  });

  it('windowOverlappingOneEdge_IsClippedAtThatEdge', () => {
    const size = { x: 4000, y: 2000 };

    const region = regionFromImageRect({ x: 3000, y: 1000, width: 2000, height: 2000 }, size);

    expect(region).toEqual({ x: 0.75, y: 0.5, width: 0.25, height: 0.5 });
  });

  it('windowOutsideTheImage_GivesNull', () => {
    expect(regionFromImageRect({ x: 5000, y: 0, width: 100, height: 100 }, { x: 4000, y: 2000 })).toBeNull();
    expect(regionFromImageRect({ x: -200, y: 0, width: 100, height: 100 }, { x: 4000, y: 2000 })).toBeNull();
  });

  it('deepZoom_At1e5OfTheImage_KeepsItsSize', () => {
    const size = { x: 200000, y: 100000 };
    const region = { x: 0.123456, y: 0.654321, width: 1e-5, height: 1e-5 };

    const back = regionFromImageRect(imageRectFromRegion(region, size), size);

    expect(back!.width).toBeCloseTo(1e-5, 12);
    expect(back!.height).toBeCloseTo(1e-5, 12);
    expect(back!.x).toBeCloseTo(0.123456, 12);
    expect(validRegion(back)).toBe(true);
  });

  it.each([[Number.NaN], [Number.POSITIVE_INFINITY]])('nonFiniteNumbers_%s_GiveNull', (bad) => {
    expect(regionFromImageRect({ x: bad, y: 0, width: 10, height: 10 }, { x: 100, y: 100 })).toBeNull();
    expect(regionFromImageRect({ x: 0, y: 0, width: 10, height: 10 }, { x: 0, y: 100 })).toBeNull();
  });
});

describe('validRegion', () => {
  it.each([
    [{ x: 0, y: 0, width: 1, height: 1 }, true],
    [{ x: 0.5, y: 0.5, width: 0.5, height: 0.5 }, true],
    [{ x: 0.5, y: 0.5, width: 0.6, height: 0.5 }, false],
    [{ x: -0.1, y: 0, width: 0.5, height: 0.5 }, false],
    [{ x: 0, y: 0, width: 0, height: 0.5 }, false],
    [{ x: 1, y: 0, width: 0.5, height: 0.5 }, false],
    [{ x: Number.NaN, y: 0, width: 0.5, height: 0.5 }, false],
    [null, false],
    [undefined, false],
  ])('validRegion_%j_Is%s', (region, expected) => {
    expect(validRegion(region)).toBe(expected);
  });
});

describe('regionToOpen (?view=<commentId>)', () => {
  const region = { x: 0.1, y: 0.2, width: 0.3, height: 0.4 };
  const comments = [
    { id: 'a', documentId: 'slide', removed: false, viewRegion: region },
    { id: 'b', documentId: 'other', removed: false, viewRegion: region },
    { id: 'c', documentId: 'slide', removed: true, viewRegion: null },
    { id: 'd', documentId: 'slide', removed: false, viewRegion: null },
    { id: 'e', documentId: 'slide', removed: false, viewRegion: { x: 2, y: 0, width: 1, height: 1 } },
  ];

  it('theCommentOnThisFile_GivesItsRegion', () => expect(regionToOpen(comments, 'a', 'slide')).toEqual(region));

  it.each([
    ['unknown id', 'zzz', 'slide'],
    ['no id', null, 'slide'],
    ['no file open', 'a', null],
    ['comment on another file', 'b', 'slide'],
    ['removed comment', 'c', 'slide'],
    ['comment without a view', 'd', 'slide'],
    ['region outside the image', 'e', 'slide'],
  ])('%s_IsIgnored', (_name, id, document) => expect(regionToOpen(comments, id, document)).toBeNull());
});

interface FakeCanvas { width: number; height: number; getContext: (kind: string) => unknown; toDataURL: (type: string, quality: number) => string }

function fakeCanvas(width: number, height: number, options: { dataUrl?: string; dataUrls?: string[]; throws?: boolean; noContext?: boolean } = {}) {
  const calls: unknown[][] = [];
  const qualities: number[] = [];
  const canvas: FakeCanvas = {
    width,
    height,
    getContext: () => (options.noContext ? null : { fillStyle: '', fillRect: () => undefined, drawImage: (...args: unknown[]) => calls.push(args) }),
    toDataURL: (_type: string, quality: number) => {
      if (options.throws) throw new DOMException('Tainted canvases may not be exported.', 'SecurityError');
      qualities.push(quality);
      return options.dataUrls?.[qualities.length - 1] ?? options.dataUrl ?? 'data:image/jpeg;base64,QUJD';
    },
  };
  return { canvas: canvas as unknown as HTMLCanvasElement, calls, qualities };
}

describe('thumbnailFromCanvas', () => {
  it('wideViewer_LongestSideIs150AndAspectIsKept', () => {
    const source = fakeCanvas(1200, 600);
    const made = fakeCanvas(1, 1);

    const result = thumbnailFromCanvas(source.canvas, null, () => made.canvas);

    expect(result).toBe('QUJD');
    expect([made.canvas.width, made.canvas.height]).toEqual([THUMBNAIL_SIDE, 75]);
  });

  it('tallViewer_FitsInto150x150', () => {
    const source = fakeCanvas(500, 1000);
    const made = fakeCanvas(1, 1);

    thumbnailFromCanvas(source.canvas, null, () => made.canvas);

    expect([made.canvas.width, made.canvas.height]).toEqual([75, THUMBNAIL_SIDE]);
  });

  it('smallCanvas_IsNotEnlarged', () => {
    const source = fakeCanvas(100, 60);
    const made = fakeCanvas(1, 1);

    thumbnailFromCanvas(source.canvas, null, () => made.canvas);

    expect([made.canvas.width, made.canvas.height]).toEqual([100, 60]);
  });

  it('crop_IsTheOnlyPartDrawn_ClampedToTheCanvas', () => {
    const source = fakeCanvas(1000, 800);
    const made = fakeCanvas(1, 1);

    thumbnailFromCanvas(source.canvas, { x: 200, y: 100, width: 2000, height: 300 }, () => made.canvas);

    expect(made.calls[0]!.slice(1)).toEqual([200, 100, 800, 300, 0, 0, made.canvas.width, made.canvas.height]);
    expect([made.canvas.width, made.canvas.height]).toEqual([150, 56]);
  });

  it('pictureOverTheServerLimit_IsTriedOnceMoreAtLowerQuality', () => {
    const big = `data:image/jpeg;base64,${'A'.repeat(MAX_THUMBNAIL_CHARS + 4)}`;
    const small = `data:image/jpeg;base64,${'B'.repeat(MAX_THUMBNAIL_CHARS)}`;
    const made = fakeCanvas(1, 1, { dataUrls: [big, small] });

    const result = thumbnailFromCanvas(fakeCanvas(600, 400).canvas, null, () => made.canvas);

    expect(result).toBe('B'.repeat(MAX_THUMBNAIL_CHARS));
    expect(made.qualities).toEqual([0.8, 0.5]);
  });

  it('pictureStillOverTheLimit_GivesNullSoTheViewGoesWithoutAThumbnail', () => {
    const big = `data:image/jpeg;base64,${'A'.repeat(MAX_THUMBNAIL_CHARS + 4)}`;
    const made = fakeCanvas(1, 1, { dataUrl: big });

    const result = thumbnailFromCanvas(fakeCanvas(600, 400).canvas, null, () => made.canvas);

    expect(result).toBeNull();
    expect(made.qualities).toEqual([0.8, 0.5]);
  });

  it('pictureWithinTheLimit_IsNotEncodedTwice', () => {
    const made = fakeCanvas(1, 1);

    thumbnailFromCanvas(fakeCanvas(600, 400).canvas, null, () => made.canvas);

    expect(made.qualities).toEqual([0.8]);
  });

  it('unreadableCanvas_GivesNullAndDoesNotThrow', () => {
    const source = fakeCanvas(600, 400);
    const tainted = fakeCanvas(1, 1, { throws: true });

    expect(() => thumbnailFromCanvas(source.canvas, null, () => tainted.canvas)).not.toThrow();
    expect(thumbnailFromCanvas(source.canvas, null, () => tainted.canvas)).toBeNull();
  });

  it.each([
    ['no canvas', null],
    ['empty canvas', fakeCanvas(0, 0).canvas],
  ])('%s_GivesNull', (_name, canvas) => expect(thumbnailFromCanvas(canvas as HTMLCanvasElement | null)).toBeNull());

  it('noContext_GivesNull', () => {
    const made = fakeCanvas(1, 1, { noContext: true });

    expect(thumbnailFromCanvas(fakeCanvas(300, 300).canvas, null, () => made.canvas)).toBeNull();
  });

  it('crop_OutsideTheCanvas_GivesNull', () => {
    expect(thumbnailFromCanvas(fakeCanvas(300, 300).canvas, { x: 400, y: 0, width: 50, height: 50 })).toBeNull();
  });

  it('answerThatIsNotAJpegDataUrl_GivesNull', () => {
    const made = fakeCanvas(1, 1, { dataUrl: 'data:image/png;base64,QUJD' });

    expect(thumbnailFromCanvas(fakeCanvas(300, 300).canvas, null, () => made.canvas)).toBeNull();
  });
});

describe('captureView', () => {
  it('slideOpen_GivesTheRegionAndThePicture', () => {
    const viewer = { currentRegion: () => ({ x: 0.1, y: 0.2, width: 0.3, height: 0.4 }), captureThumbnail: () => 'QUJD' };

    expect(captureView(viewer)).toEqual({ region: { x: 0.1, y: 0.2, width: 0.3, height: 0.4 }, thumbnail: 'QUJD' });
  });

  it('pictureNotReadable_KeepsTheRegion', () => {
    const viewer = { currentRegion: () => ({ x: 0, y: 0, width: 1, height: 1 }), captureThumbnail: () => null };

    expect(captureView(viewer)).toEqual({ region: { x: 0, y: 0, width: 1, height: 1 }, thumbnail: null });
  });

  it.each([[null], [undefined], [{ currentRegion: () => null, captureThumbnail: () => 'QUJD' }]])('noSlideOpen_%j_GivesNull', (viewer) => {
    expect(captureView(viewer as Parameters<typeof captureView>[0])).toBeNull();
  });
});
