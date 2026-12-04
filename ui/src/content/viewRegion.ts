import type { ViewRegion } from '../api/types';

// VIEW1: the visible area of a slide as fractions (0..1) of the image's own width and height, and the small picture of it. The
// numbers and ranges are the server's (api-for-ui.md §7.5): width and height at least MIN_SIDE, the area inside the image.
export interface Rect { x: number; y: number; width: number; height: number }
export interface Size { x: number; y: number }
export type Region = Pick<ViewRegion, 'x' | 'y' | 'width' | 'height'>;
// What the comment box sends with a slide comment: the area and the picture of it (null when the canvas could not be read).
export interface ViewCapture { region: Region; thumbnail: string | null }

export const MIN_SIDE = 1e-6;
export const THUMBNAIL_SIDE = 150;
// The server takes at most 24 KB of picture bytes, which is 32,768 base64 characters (api-for-ui.md §7.5). A picture over it is tried once more at
// the lower quality, then left out: the comment keeps its area and the UI frames it on the slide's thumbnail.
export const MAX_THUMBNAIL_CHARS = 32_768;
const JPEG_QUALITY = 0.8;
const JPEG_QUALITY_RETRY = 0.5;

// The rectangle in image pixels (what OpenSeadragon's viewportToImageRectangle gives) as fractions of the image, clipped to the
// image; null when nothing of the image is in it (or less than MIN_SIDE).
export function regionFromImageRect(rect: Rect, size: Size): Region | null {
  if (!(size.x > 0) || !(size.y > 0) || ![rect.x, rect.y, rect.width, rect.height].every(Number.isFinite)) return null;
  const left = Math.max(0, rect.x / size.x);
  const top = Math.max(0, rect.y / size.y);
  const right = Math.min(1, (rect.x + rect.width) / size.x);
  const bottom = Math.min(1, (rect.y + rect.height) / size.y);
  const width = right - left;
  const height = bottom - top;
  if (!(width >= MIN_SIDE) || !(height >= MIN_SIDE) || left >= 1 || top >= 1) return null;
  return { x: left, y: top, width, height };
}

// The way back: the region as a rectangle in image pixels (OpenSeadragon's imageToViewportRectangle takes it).
export function imageRectFromRegion(region: Region, size: Size): Rect {
  return { x: region.x * size.x, y: region.y * size.y, width: region.width * size.x, height: region.height * size.y };
}

// A region address of the page (a comment's view) only counts when it is a rectangle inside the image.
export function validRegion(region: Region | null | undefined): region is Region {
  return !!region && [region.x, region.y, region.width, region.height].every(Number.isFinite)
    && region.x >= 0 && region.y >= 0 && region.x < 1 && region.y < 1 && region.width >= MIN_SIDE && region.height >= MIN_SIDE
    && region.x + region.width <= 1 + MIN_SIDE && region.y + region.height <= 1 + MIN_SIDE;
}

// The picture of the viewer: the `crop` of the canvas (canvas pixels; the whole canvas when null), at most THUMBNAIL_SIDE on its longest side
// (never enlarged), as a JPEG, returned as base64 without the data-URL prefix. Null when the canvas cannot be read (a tainted canvas
// throws), is empty, or the crop is empty, or the picture stays over MAX_THUMBNAIL_CHARS at the lower quality: the comment is then sent with the area only. Never throws.
export function thumbnailFromCanvas(
  source: HTMLCanvasElement | null | undefined,
  crop: Rect | null = null,
  makeCanvas: () => HTMLCanvasElement = () => document.createElement('canvas'),
): string | null {
  try {
    if (!source || !(source.width > 0) || !(source.height > 0)) return null;
    const left = Math.min(Math.max(crop?.x ?? 0, 0), source.width);
    const top = Math.min(Math.max(crop?.y ?? 0, 0), source.height);
    const right = Math.min(Math.max((crop ? crop.x + crop.width : source.width), 0), source.width);
    const bottom = Math.min(Math.max((crop ? crop.y + crop.height : source.height), 0), source.height);
    const width = right - left;
    const height = bottom - top;
    if (!(width >= 1) || !(height >= 1)) return null;
    const scale = Math.min(1, THUMBNAIL_SIDE / Math.max(width, height));
    const out = makeCanvas();
    out.width = Math.max(1, Math.round(width * scale));
    out.height = Math.max(1, Math.round(height * scale));
    const context = out.getContext('2d');
    if (!context) return null;
    // A JPEG has no transparency: paper white under what the viewer left empty.
    context.fillStyle = '#ffffff';
    context.fillRect(0, 0, out.width, out.height);
    context.drawImage(source, left, top, width, height, 0, 0, out.width, out.height);
    for (const quality of [JPEG_QUALITY, JPEG_QUALITY_RETRY]) {
      const match = /^data:image\/jpeg;base64,([A-Za-z0-9+/=]+)$/.exec(out.toDataURL('image/jpeg', quality));
      if (!match) return null;
      if (match[1]!.length <= MAX_THUMBNAIL_CHARS) return match[1]!;
    }
    return null;
  } catch {
    return null;
  }
}

// The comment box's view of a viewer (SlideViewer exposes both calls): the area and its picture, or null while no slide is open.
export interface RegionSource {
  currentRegion(): Region | null;
  captureThumbnail(): string | null;
}

export function captureView(viewer: RegionSource | null | undefined): ViewCapture | null {
  const region = viewer?.currentRegion() ?? null;
  return region ? { region, thumbnail: viewer?.captureThumbnail() ?? null } : null;
}

// ?view=<commentId> on an image's address: the area that comment saved, when it is a comment the caller sees (a hidden or unknown id is not in the list),
// not removed, on this file, and carries a rectangle inside the image; otherwise null and the file opens as usual.
export function regionToOpen(
  comments: readonly { id: string; documentId: string | null; removed: boolean; viewRegion?: Region | null }[],
  commentId: string | null,
  documentId: string | null,
): Region | null {
  if (!commentId || !documentId) return null;
  const found = comments.find((c) => c.id === commentId && !c.removed && c.documentId === documentId);
  return found && validRegion(found.viewRegion) ? found.viewRegion : null;
}
