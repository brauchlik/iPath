// What the pairing code gives the app: the server address and the 8-symbol code, from the scanned QR text
// (ipath://pair?server=<url>&code=<code>) or typed by hand. https only; a development build may allow http for a local stub server.
export interface PairingTarget {
  server: string;
  code: string;
}

export type PairingTextError = 'format' | 'insecure' | 'code';

export type Parsed<T> = { ok: true; value: T } | { ok: false; error: PairingTextError };

export interface ParseOptions {
  allowHttp?: boolean;
}

const codePattern = /^[A-HJ-NP-Z2-9]{8}$/;

export function normalizeCode(input: string): string | null {
  const code = input.replace(/[\s-]/g, '').toUpperCase();
  return codePattern.test(code) ? code : null;
}

// The server address as the API's base: scheme and host (and a path prefix, if the server lives under one) without the closing slash.
export function normalizeServer(input: string, options: ParseOptions = {}): Parsed<string> {
  let text = input.trim();
  if (text === '') return { ok: false, error: 'format' };
  if (!/^[a-z][a-z0-9+.-]*:\/\//i.test(text)) text = `https://${text}`;
  let url: URL;
  try {
    url = new URL(text);
  } catch {
    return { ok: false, error: 'format' };
  }

  if (url.protocol === 'http:' && options.allowHttp) {
    // Allowed in development builds only.
  } else if (url.protocol !== 'https:') {
    return { ok: false, error: url.protocol === 'http:' ? 'insecure' : 'format' };
  }

  if (url.username !== '' || url.password !== '' || url.search !== '' || url.hash !== '' || url.hostname === '') {
    return { ok: false, error: 'format' };
  }

  return { ok: true, value: (url.origin + url.pathname).replace(/\/+$/, '') };
}

export function parsePairingUri(text: string, options: ParseOptions = {}): Parsed<PairingTarget> {
  let url: URL;
  try {
    url = new URL(text.trim());
  } catch {
    return { ok: false, error: 'format' };
  }

  if (url.protocol !== 'ipath:' || url.hostname !== 'pair') return { ok: false, error: 'format' };
  const server = normalizeServer(url.searchParams.get('server') ?? '', options);
  if (!server.ok) return server;
  const code = normalizeCode(url.searchParams.get('code') ?? '');
  return code ? { ok: true, value: { server: server.value, code } } : { ok: false, error: 'code' };
}

export function typedTarget(serverText: string, codeText: string, options: ParseOptions = {}): Parsed<PairingTarget> {
  const server = normalizeServer(serverText, options);
  if (!server.ok) return server;
  const code = normalizeCode(codeText);
  return code ? { ok: true, value: { server: server.value, code } } : { ok: false, error: 'code' };
}

// Anything that is not a plain address would let a hostile QR code send the token elsewhere than the person saw: the host is shown.
export const serverHost = (server: string): string => new URL(server).host;
