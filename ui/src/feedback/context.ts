// The context sent with feedback (FB1 rules S5 to S7), built here from an explicit source and nothing else: every field is copied by name,
// so an extra property on the source never reaches the context. The server rebuilds it from the same allow-list. Never case text, titles,
// comment text, search text, file names, screenshots or bodies: paths keep ids and fixed words only.
export interface RecordedCall {
  method: string;
  path: string;
  status: number;
  time: string;
}

export interface RecordedError {
  message: string;
  time: string;
}

export interface ContextSource {
  // The matched route's pattern ("/cases/:caseId/images/:imageId") and its parameter values.
  routePattern: string;
  routeParams: Readonly<Record<string, string | readonly string[] | undefined>>;
  version: string;
  commit: string;
  userAgent: string;
  width: number;
  height: number;
  now: Date;
  userId: string;
  failedCalls: readonly RecordedCall[];
  errors: readonly RecordedError[];
}

export interface FeedbackContext {
  page: { route: string; path: string };
  version: string;
  commit: string;
  browser: string;
  window: { width: number; height: number };
  time: string;
  userId: string;
  failedCalls: RecordedCall[];
  errors: RecordedError[];
}

const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const word = /^[a-z][a-z0-9-]{0,31}$/;
const parameter = /^:[A-Za-z]{1,32}$/;
const maxSegments = 12;
const maxMessage = 200;
export const maxRecent = 10;

// A GUID, a fixed lower-case word or a route parameter name stays; every other segment becomes ":x". The query string and the fragment go.
export function cleanPath(path: string): string {
  const end = path.search(/[?#]/);
  const segments = (end < 0 ? path : path.slice(0, end)).split('/').filter((s) => s.length > 0).slice(0, maxSegments);
  return '/' + segments.map((s) => (guid.test(s) || word.test(s) || parameter.test(s) ? s : ':x')).join('/');
}

// The route pattern with each ":param" (and any "(regex)*" tail) replaced by its value when that is a GUID, else ":x".
export function pageOf(pattern: string, params: ContextSource['routeParams']): { route: string; path: string } {
  const route = cleanPath(pattern.replace(/\(.*?\)[*+?]?/g, ''));
  const path = pattern.replace(/:([A-Za-z]+)(\(.*?\))?[*+?]?/g, (_, name: string) => {
    const value = params[name];
    const single = Array.isArray(value) ? value.join('/') : value;
    return typeof single === 'string' && guid.test(single) ? single : ':x';
  });
  return { route, path: cleanPath(path) };
}

// Chrome 131 · Windows: enough to find the spot, not a fingerprint.
export function describeBrowser(userAgent: string): string {
  const match = [/(Edg)\/(\d+)/, /(Firefox)\/(\d+)/, /(Chrome)\/(\d+)/, /(Version)\/(\d+)/].map((r) => r.exec(userAgent)).find((m) => m);
  const name = match?.[1] === 'Edg' ? 'Edge' : match?.[1] === 'Version' ? 'Safari' : (match?.[1] ?? 'Browser');
  const system = /Windows/.test(userAgent)
    ? 'Windows'
    : /Android/.test(userAgent)
      ? 'Android'
      : /iPhone|iPad/.test(userAgent)
        ? 'iOS'
        : /Mac OS/.test(userAgent)
          ? 'macOS'
          : /Linux/.test(userAgent)
            ? 'Linux'
            : '';
  return [match ? `${name} ${match[2]}` : name, system].filter(Boolean).join(' · ');
}

// An error message never carries a value (the server applies the same rule): every quoted span becomes "…", anything after a quote left
// open goes (browsers and libraries quote their input, e.g. JSON.parse), and so does everything from the first "?" on. Trimmed.
export function cleanMessage(message: string): string {
  const quoted = (message.split('?')[0] ?? '').replace(/"[^"]*"|'[^']*'|`[^`]*`|“[^”]*”/g, '');
  const open = quoted.search(/["'`“”]/);
  return (open >= 0 ? quoted.slice(0, open) : quoted).replaceAll('', '"…"').replace(/\s+/g, ' ').trim().slice(0, maxMessage);
}

export function buildFeedbackContext(source: ContextSource): FeedbackContext {
  return {
    page: pageOf(source.routePattern, source.routeParams),
    version: source.version,
    commit: source.commit,
    browser: describeBrowser(source.userAgent),
    window: { width: Math.round(source.width), height: Math.round(source.height) },
    time: source.now.toISOString(),
    userId: source.userId,
    failedCalls: source.failedCalls.slice(-maxRecent).map((c) => ({ method: c.method, path: cleanPath(c.path), status: c.status, time: c.time })),
    errors: source.errors.slice(-maxRecent).map((e) => ({ message: cleanMessage(e.message), time: e.time })),
  };
}
