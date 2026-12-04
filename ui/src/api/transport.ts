// Where the API calls go and how they sign in. The web UI keeps the defaults: same origin, the session cookie. The mobile app (apps/mobile)
// configures a server address and a device token, so every call, image, tile and the live stream carry `Authorization: Bearer` and nothing
// secret is ever put into a URL.
export interface Transport {
  baseUrl: string;
  bearer: boolean;
  headers: () => Record<string, string>;
  // Called for a 401 with the problem's code (Device.Removed, Device.Expired, Device.Refused) so the app can show its own screen; the failure is still returned.
  onUnauthorized: ((code: string | null) => void) | null;
}

const web: Transport = { baseUrl: '', bearer: false, headers: () => ({}), onUnauthorized: null };
let current: Transport = web;

export function configureTransport(next: Partial<Transport>): void {
  current = { ...web, ...next };
}

export const transport = (): Transport => current;

export const apiUrl = (path: string): string => current.baseUrl + path;

// Images behind the token: an <img> cannot send a header, so the bytes are fetched with it and shown from an object URL.
// The caller revokes the URL (URL.revokeObjectURL) when the picture is gone.
// What may be sent to the paired server with the token: a path under /api/, nothing that climbs out of it (a dot segment, plain or percent-encoded, an encoded
// slash or backslash), no backslash, no control character. The path is the part before ? and #.
const hasUnsafeCharacter = (text: string): boolean => [...text].some((c) => c === '\\' || c.charCodeAt(0) <= 0x1f || c.charCodeAt(0) === 0x7f);
export function isApiPath(path: string): boolean {
  if (!path.startsWith('/api/') || hasUnsafeCharacter(path)) return false;
  return (path.split(/[?#]/, 1)[0] ?? '').split('/').every((segment) => {
    try {
      const plain = decodeURIComponent(segment);
      return plain !== '.' && plain !== '..' && !/[\\/]/.test(plain);
    } catch {
      return false;
    }
  });
}

// An address the SERVER handed out (original, download, thumbnails.*: absolute, built from its public address, docs/api-for-ui.md 7.5) as the path this app may
// ask for, or null when it must not be asked for at all. In the app (token) only the paired server's own origin passes, and only as a path under /api/ without
// user info; a foreign host, another scheme or port, a protocol-relative //host, a path outside /api/ or one that climbs out of it is refused, so a value in a
// server answer can never make the app send its token (or any request) anywhere else. In the web UI (cookie, always the page's own site) every address is
// taken as its path, as before.
export function serverPath(address: string): string | null {
  // A malformed answer (null, a number, nothing) is refused, not an error: the file is then "unavailable".
  if (typeof address !== 'string' || address === '') return null;
  if (!current.bearer) {
    try {
      const url = new URL(address, typeof window === 'undefined' ? 'http://localhost' : window.location.origin);
      return `${url.pathname}${url.search}`;
    } catch {
      return null;
    }
  }

  if (address.startsWith('//') || hasUnsafeCharacter(address)) return null;
  try {
    const base = new URL(current.baseUrl);
    const url = new URL(address, base);
    if (url.origin !== base.origin || url.username !== '' || url.password !== '') return null;
    const path = `${url.pathname}${url.search}`;
    return isApiPath(path) ? path : null;
  } catch {
    return null;
  }
}

// A refused answer: the status only (never an address or a body), so a caller can tell a server's "no" from a connection that failed.
export class HttpStatusError extends Error {
  constructor(readonly status: number) {
    super(`HTTP ${status}`);
  }
}

// A 200 answer whose bytes are not a picture (a proxy's own page): the class is "not a picture", the request itself did not fail.
export class NotAPictureError extends Error {
  constructor() {
    super('The answer is not an image');
  }
}

// One place for token-carrying GETs of the app: an API path only (a value from a server answer cannot name another address), the header, no
// cookie, no redirect followed, nothing kept in the web view's cache.
export async function fetchAuthorized(path: string, signal?: AbortSignal): Promise<Response> {
  if (!isApiPath(path)) throw new Error(`API paths start with /api/: ${path}`);
  const response = await fetch(apiUrl(path), { headers: current.headers(), credentials: 'omit', redirect: 'error', cache: 'no-store', signal });
  if (!response.ok) {
    if (response.status === 401) current.onUnauthorized?.(await problemCode(response));
    throw new HttpStatusError(response.status);
  }

  return response;
}

// The app's offline copy of pictures (apps/mobile): asked first, filled after a network read. Only /api/images/ paths go through it (never a slide
// or another file); the web UI sets none.
export interface MediaCache {
  get: (path: string) => Promise<Blob | null>;
  put: (path: string, blob: Blob) => void;
  // Drops a stored picture (one the web view could not decode), so the next read goes to the network.
  forget?: (path: string) => Promise<void> | void;
}

let mediaCache: MediaCache | null = null;

export function setMediaCache(next: MediaCache | null): void {
  mediaCache = next;
}

// A picture fetched for display: its object URL and its bytes, and whether the bytes came from the offline copy. `store: false` leaves the copy alone (a picture
// loaded ahead of time that nobody has looked at: the caller stores it with keepPicture when it is shown).
export interface FetchedPicture {
  objectUrl: string;
  blob: Blob;
  cached: boolean;
  path: string;
}

// What a picture's bytes may be: an image type, or no type at all / a plain byte stream (a server that does not say). A 200 that is a page of text (a proxy's login,
// error or maintenance page) or JSON is not a picture and is never shown, kept or stored.
export const isPictureBlob = (blob: Blob): boolean => blob.type === '' || blob.type.startsWith('image/') || blob.type === 'application/octet-stream';

// `skipCache`: ask the network even when the copy holds the picture (the stored one could not be shown).
export async function fetchPicture(path: string, signal?: AbortSignal, store = true, skipCache = false): Promise<FetchedPicture> {
  const cache = path.startsWith('/api/images/') ? mediaCache : null;
  const cached = cache && !skipCache ? await cache.get(path).catch(() => null) : null;
  if (cached) return { objectUrl: URL.createObjectURL(cached), blob: cached, cached: true, path };
  const blob = await (await fetchAuthorized(path, signal)).blob();
  if (!isPictureBlob(blob)) throw new NotAPictureError();
  if (store) cache?.put(path, blob);
  return { objectUrl: URL.createObjectURL(blob), blob, cached: false, path };
}

// Stores a picture in the offline copy (only an /api/images/ path, and only what the app has shown).
// Drops a picture from the offline copy (only an /api/images/ path).
export async function forgetPicture(path: string): Promise<void> {
  if (path.startsWith('/api/images/')) await Promise.resolve(mediaCache?.forget?.(path)).catch(() => undefined);
}

export function keepPicture(path: string, blob: Blob): void {
  if (path.startsWith('/api/images/')) mediaCache?.put(path, blob);
}

export async function fetchObjectUrl(path: string, signal?: AbortSignal): Promise<string> {
  return (await fetchPicture(path, signal)).objectUrl;
}

async function problemCode(response: Response): Promise<string | null> {
  try {
    const body = (await response.json()) as { code?: unknown };
    return typeof body.code === 'string' ? body.code : null;
  } catch {
    return null;
  }
}

// Why a picture is not shown, as a class and a status code only (never an address, a path, an id or a token). The test builds of the app (MOB7B)
// install a diagnostics object that writes the reason on the tile and keeps the last one for the settings screen; the web UI and the production app install none,
// and then nothing is recorded or shown.
export type PictureProblem = { reason: 'noAddress' | 'address' | 'http' | 'network' | 'cache' | 'notAPicture' | 'other'; status: number | null };

export interface PictureDiagnostics {
  record: (problem: PictureProblem) => void;
  // The reason of the LAST attempt and how many attempts were made.
  describe: (problem: PictureProblem, attempts: number) => string;
}

let diagnostics: PictureDiagnostics | null = null;

export function setPictureDiagnostics(next: PictureDiagnostics | null): void {
  diagnostics = next;
}

export const pictureDiagnostics = (): PictureDiagnostics | null => diagnostics;

export function pictureProblemOf(error: unknown): PictureProblem {
  if (error instanceof HttpStatusError) return { reason: 'http', status: error.status };
  if (error instanceof NotAPictureError) return { reason: 'notAPicture', status: null };
  // A failed fetch is a TypeError in a browser; anything else is unexpected and says so (only a refused address is ever called an address problem).
  if (error instanceof TypeError) return { reason: 'network', status: null };
  return { reason: 'other', status: null };
}
