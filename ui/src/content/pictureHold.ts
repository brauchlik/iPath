import { apiUrl, fetchPicture, keepPicture, transport, type FetchedPicture } from '../api/transport';
import type { SlideSource } from './slideSource';

// MOB7: the neighbours of the picture in full screen, loaded in the background once the current picture is shown (never before, never more than one step
// each way). A plain image only: a slide's tiles are a request per view and its descriptor is no use without them, so slides are not preloaded.
// The requests are the viewer's own, nothing new: in the app the same fetch with the device token (ADR 0002), in the web UI a hidden image of the same
// address (the viewer's own request is then answered by the browser's cache).
// In the app the fetched picture is kept as an object URL (a fetch is uncached by design): the viewer takes it instead of asking again, and a picture it
// has just left stays held while it is a neighbour, so stepping back and forth fetches each picture once. Nothing outside the wanted addresses
// (current, previous, next) is kept; the holder revokes the rest.
//
// Bounds (fix round): a neighbour is loaded only when its size is known and at most `preloadMaxBytes` (8 MB: two neighbours of a phone photo are cheap,
// two originals of a camera or a scanner are not), and not at all when the phone says the person wants to save data (navigator.connection.saveData).
// A picture that is loaded ahead of time and never looked at is NEVER written to the offline copy (the copy keeps what was shown, and its room is limited): the
// viewer says `pictureShown` when it shows a held picture, and only then it is stored. A neighbour that is not wanted any more (the person paged on or left
// full screen) is aborted, so it does not keep downloading.
export const preloadMaxBytes = 8 * 1024 * 1024;

interface Held {
  object: Promise<string>;
  picture: FetchedPicture | null;
  stored: boolean;
  abort: AbortController | null;
}

const held = new Map<string, Held>();
let wanted = new Set<string>();
const hidden = new Map<string, HTMLImageElement>();

const dataSaver = (): boolean => (navigator as Navigator & { connection?: { saveData?: boolean } }).connection?.saveData === true;
const affordable = (size: number | undefined): boolean => typeof size === 'number' && Number.isFinite(size) && size > 0 && size <= preloadMaxBytes;

const forget = (url: string) => {
  const found = held.get(url);
  held.delete(url);
  if (!found) return;
  found.abort?.abort();
  void found.object.then((objectUrl) => URL.revokeObjectURL(objectUrl), () => undefined);
};

// The addresses to keep: whatever else is held (or loading in the web UI) is let go.
export function wantPictures(urls: readonly string[]): void {
  wanted = new Set(urls);
  for (const url of [...held.keys()]) if (!wanted.has(url)) forget(url);
  for (const [url, image] of [...hidden]) {
    if (wanted.has(url)) continue;
    image.onload = null;
    image.onerror = null;
    image.removeAttribute('src');
    hidden.delete(url);
  }
}

// `size` is the file's size in bytes from the case answer: unknown (or zero) is as good as too large.
export function preloadPicture(source: SlideSource | null, size?: number): void {
  if (!source || source.kind !== 'image' || !wanted.has(source.url) || !affordable(size) || dataSaver()) return;
  if (transport().bearer) {
    if (held.has(source.url)) return;
    const abort = new AbortController();
    const entry: Held = { object: Promise.resolve(''), picture: null, stored: false, abort };
    // Not stored in the offline copy here: see pictureShown.
    entry.object = fetchPicture(source.url, abort.signal, false).then((picture) => {
      entry.picture = picture;
      return picture.objectUrl;
    });
    held.set(source.url, entry);
    // A failure is not an error here: the viewer will ask itself and show its own error state.
    entry.object.catch(() => {
      if (held.get(source.url) === entry) held.delete(source.url);
    });
    return;
  }

  if (hidden.has(source.url)) return;
  const image = new Image();
  hidden.set(source.url, image);
  image.src = apiUrl(source.url);
}

// The viewer asks first: a held picture's object URL (owned by the holder, the viewer must not revoke it), or null.
export const heldPicture = (url: string): Promise<string> | null => held.get(url)?.object ?? null;

// The viewer shows a held picture now: only now it is written to the offline copy (once, and not when it came from the copy).
export function pictureShown(url: string): void {
  const entry = held.get(url);
  if (!entry?.picture || entry.stored) return;
  entry.stored = true;
  if (!entry.picture.cached) keepPicture(url, entry.picture.blob);
}

// The viewer is leaving a picture it fetched itself: kept when it is wanted (true: the holder owns the URL now), else the viewer revokes it.
export function adoptPicture(url: string, objectUrl: string): boolean {
  if (!wanted.has(url) || held.has(url)) return false;
  held.set(url, { object: Promise.resolve(objectUrl), picture: null, stored: true, abort: null });
  return true;
}
