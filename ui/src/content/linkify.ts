// Bare web addresses in plain text (legacy descriptions and comments often hold a whole-slide viewer's address), found at
// render time only: the stored text never changes. Conservative: http and https only, starting at a word boundary;
// punctuation that ends a sentence is not part of the address, and a closing parenthesis only when the address opened
// one. "www.…" without a scheme and every other scheme stay text.
export type TextSegment = { kind: 'text'; text: string } | { kind: 'link'; href: string; host: string };

const candidate = /\bhttps?:\/\/[^\s<>"'`]+/gi;
const trailing = '.,;:!?';

// One pass from the end, the parentheses counted once: linear, also for a long run of ")" or "." (P1d review).
function trim(raw: string): string {
  let open = 0;
  let close = 0;
  for (const char of raw) {
    if (char === '(') open++;
    else if (char === ')') close++;
  }

  let end = raw.length;
  while (end > 0) {
    const char = raw[end - 1] as string;
    if (trailing.includes(char)) {
      end--;
    } else if (char === ')' && open < close) {
      end--;
      close--;
    } else {
      break;
    }
  }

  return raw.slice(0, end);
}

// The address as a link target, or null when it is not an absolute http(s) URL with a host.
export function safeLink(raw: string): { href: string; host: string } | null {
  try {
    const url = new URL(raw);
    if ((url.protocol !== 'http:' && url.protocol !== 'https:') || url.hostname === '') return null;
    return { href: url.href, host: url.hostname };
  } catch {
    return null;
  }
}

export function linkify(text: string): TextSegment[] {
  const segments: TextSegment[] = [];
  let last = 0;
  for (const match of text.matchAll(candidate)) {
    const start = match.index;
    const url = trim(match[0]);
    const link = safeLink(url);
    if (!link) continue;
    if (start > last) segments.push({ kind: 'text', text: text.slice(last, start) });
    segments.push({ kind: 'link', ...link });
    last = start + url.length;
  }

  if (last < text.length) segments.push({ kind: 'text', text: text.slice(last) });
  return segments;
}
