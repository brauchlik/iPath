// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { configureTransport, fetchAuthorized, isApiPath, serverPath } from '../../src/api/transport';

// MOB7 (security): an address in a server answer may only ever name the paired server's own /api/ path. The token must never travel anywhere else.
const app = () => configureTransport({ baseUrl: 'https://ipath.example.org', bearer: true, headers: () => ({ Authorization: 'Bearer secret-token' }) });

afterEach(() => {
  configureTransport({});
  vi.unstubAllGlobals();
});

describe('serverPath in the app', () => {
  beforeEach(app);

  it.each([
    ['https://ipath.example.org/api/images/a/thumbnails/small', '/api/images/a/thumbnails/small'],
    ['https://IPATH.example.org/api/images/a', '/api/images/a'],
    ['https://ipath.example.org:443/api/images/a?x=1', '/api/images/a?x=1'],
    ['/api/images/a', '/api/images/a'],
    ['/api/files/b/dzi', '/api/files/b/dzi'],
    ['/api/images/a%20b', '/api/images/a%20b'],
  ])('serverPath_Accepts_%s', (address, expected) => {
    expect(serverPath(address)).toBe(expected);
  });

  it.each([
    ['a foreign host', 'https://evil.example.net/api/images/a'],
    ['a foreign host with the same suffix', 'https://ipath.example.org.evil.net/api/images/a'],
    ['another port', 'https://ipath.example.org:8443/api/images/a'],
    ['another scheme', 'http://ipath.example.org/api/images/a'],
    ['a script scheme', 'javascript:alert(1)'],
    ['a data address', 'data:image/png;base64,AAAA'],
    ['user info', 'https://user:pass@ipath.example.org/api/images/a'],
    ['user info that hides the host', 'https://ipath.example.org@evil.example.net/api/images/a'],
    ['a protocol-relative address', '//evil.example.net/api/images/a'],
    ['a protocol-relative address of the own host', '//ipath.example.org/api/images/a'],
    ['a backslash host', '/\\evil.example.net/api/images/a'],
    ['a path outside /api/', '/other/images/a'],
    ['a path outside /api/ on the own host', 'https://ipath.example.org/account/me'],
    ['the root', '/'],
    ['a dot segment', '/api/../account/me'],
    ['an encoded dot segment', '/api/%2e%2e/account/me'],
    ['an upper-case encoded dot segment', '/api/%2E%2E/account/me'],
    ['an encoded slash', '/api/images/..%2faccount'],
    ['an encoded backslash', '/api/images/..%5caccount'],
    ['a backslash', '/api\\images/a'],
    ['a control character', '/api/images/a\n'],
    ['an empty string', ''],
  ])('serverPath_Refuses_%s', (_name, address) => {
    expect(serverPath(address)).toBeNull();
  });
});

describe('serverPath with a malformed answer', () => {
  it.each([[null], [undefined], [42], [{}], ['']])('serverPath_NotAnAddress_%s_RefusesInTheAppAndInTheWeb', (address) => {
    app();
    expect(serverPath(address as unknown as string)).toBeNull();
    configureTransport({});
    expect(serverPath(address as unknown as string)).toBeNull();
  });
});

describe('serverPath in the web UI', () => {
  it('serverPath_TheCookieSite_TakesEveryAddressAsItsPath', () => {
    configureTransport({});
    expect(serverPath('https://anything.example.net/api/images/a?x=1')).toBe('/api/images/a?x=1');
    expect(serverPath('/api/images/a')).toBe('/api/images/a');
  });
});

describe('isApiPath and fetchAuthorized', () => {
  it.each(['/api/x', '/api/images/a?x=../y', '/api/a%2Eb'])('isApiPath_Accepts_%s', (path) => {
    expect(isApiPath(path)).toBe(true);
  });

  it.each(['api/x', '/apix', '/api/../x', '/api/%2e%2e/x', '/api/a/./b', '/api/a%2fb', '/api/a%5Cb', '/api/a\\b', '//evil/api/x', 'https://ipath.example.org/api/x'])('isApiPath_Refuses_%s', (path) => {
    expect(isApiPath(path)).toBe(false);
  });

  it('fetchAuthorized_AnythingButAnApiPath_ThrowsAndSendsNothing', async () => {
    app();
    const fetchSpy = vi.fn();
    vi.stubGlobal('fetch', fetchSpy);
    for (const path of ['https://evil.example.net/api/images/a', '/api/../account/me', '/api/%2e%2e/account/me', '//evil.example.net/api/x']) {
      await expect(fetchAuthorized(path)).rejects.toThrow();
    }

    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it('fetchAuthorized_AnApiPath_SendsTheTokenToThePairedServerOnly', async () => {
    app();
    const fetchSpy = vi.fn(() => Promise.resolve(new Response('x')));
    vi.stubGlobal('fetch', fetchSpy);
    await fetchAuthorized('/api/images/a');
    expect(fetchSpy).toHaveBeenCalledWith('https://ipath.example.org/api/images/a', expect.objectContaining({ headers: { Authorization: 'Bearer secret-token' }, credentials: 'omit', redirect: 'error' }));
  });
});
