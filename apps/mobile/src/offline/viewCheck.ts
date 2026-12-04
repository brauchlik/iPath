import type { ViewRegion } from '@ui/api/types';
import { MAX_THUMBNAIL_CHARS, validRegion } from '@ui/content/viewRegion';

// VIEW1-APP (review S2): the area of a slide comment is checked before it enters the outbox and again when a row is read, so a view the server would refuse is never
// sent as it is. The numbers follow the shared `validRegion` (the server's range rules), the picture must be base64 of a JPEG (its first bytes FF D8 FF are "/9j/") of at
// most the server's 24 KB (32,768 characters). A bad picture is dropped and the area kept; a bad area drops the view; the text always goes.
const base64 = /^[A-Za-z0-9+/]+={0,2}$/;

export function checkedView(value: unknown): ViewRegion | null {
  if (!value || typeof value !== 'object') return null;
  const view = value as Partial<ViewRegion>;
  const area = { x: view.x as number, y: view.y as number, width: view.width as number, height: view.height as number };
  if (!validRegion(area)) return null;
  const picture = view.thumbnail;
  const keep = typeof picture === 'string' && picture.length <= MAX_THUMBNAIL_CHARS && picture.startsWith('/9j/') && base64.test(picture);
  return keep ? { ...area, thumbnail: picture } : area;
}
