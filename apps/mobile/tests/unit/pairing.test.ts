import { describe, expect, it } from 'vitest';
import { compareVersions, isTooOld } from '../../src/session/appVersion';
import { loadPairing, savePairing, clearPairing, type Pairing } from '../../src/session/pairingStore';
import { normalizeCode, normalizeServer, parsePairingUri, serverHost, typedTarget } from '../../src/session/pairingText';
import { redeemCode } from '../../src/session/redeem';
import { memorySecureStorage } from '../../src/platform/web';

const uri = (server: string, code: string) => `ipath://pair?server=${encodeURIComponent(server)}&code=${code}`;

describe('pairing text', () => {
  it('parsePairingUri_QrText_GivesServerAndCode', () => {
    const parsed = parsePairingUri(uri('https://ipath.example.test', '7KQ2M9XD'));
    expect(parsed).toEqual({ ok: true, value: { server: 'https://ipath.example.test', code: '7KQ2M9XD' } });
  });

  it('parsePairingUri_UnencodedServerAndLowerCaseCode_Works', () => {
    const parsed = parsePairingUri('ipath://pair?server=https://ipath.example.test/&code=7kq2-m9xd');
    expect(parsed).toEqual({ ok: true, value: { server: 'https://ipath.example.test', code: '7KQ2M9XD' } });
  });

  it.each([
    ['https://ipath.example.test/pair?code=7KQ2M9XD', 'format'],
    ['ipath://other?server=https://x.test&code=7KQ2M9XD', 'format'],
    ['not a url', 'format'],
    [uri('http://ipath.example.test', '7KQ2M9XD'), 'insecure'],
    [uri('https://user:pass@ipath.example.test', '7KQ2M9XD'), 'format'],
    [uri('https://ipath.example.test?x=1', '7KQ2M9XD'), 'format'],
    [uri('https://ipath.example.test', '0000IIII'), 'code'],
    [uri('https://ipath.example.test', ''), 'code'],
  ])('parsePairingUri_%s_Refused_%s', (text, error) => {
    expect(parsePairingUri(text)).toEqual({ ok: false, error });
  });

  it('normalizeServer_HttpOnlyWhenADevelopmentBuildAllowsIt', () => {
    expect(normalizeServer('http://127.0.0.1:5190')).toEqual({ ok: false, error: 'insecure' });
    expect(normalizeServer('http://127.0.0.1:5190', { allowHttp: true })).toEqual({ ok: true, value: 'http://127.0.0.1:5190' });
  });

  it('normalizeServer_BareHost_BecomesHttps', () => {
    expect(normalizeServer('ipath.example.test')).toEqual({ ok: true, value: 'https://ipath.example.test' });
    expect(normalizeServer('ftp://ipath.example.test')).toEqual({ ok: false, error: 'format' });
  });

  it('normalizeCode_SpacesDashesAndCase_AreIgnored_AmbiguousSymbolsRefused', () => {
    expect(normalizeCode(' 7kq2 m9xd ')).toBe('7KQ2M9XD');
    expect(normalizeCode('7KQ2-M9XD')).toBe('7KQ2M9XD');
    expect(normalizeCode('7KQ2M9X')).toBeNull();
    expect(normalizeCode('7KQ2M9XO')).toBeNull();
  });

  it('typedTarget_ServerAndCode_Works', () => {
    expect(typedTarget('ipath.example.test', '7kq2m9xd')).toEqual({ ok: true, value: { server: 'https://ipath.example.test', code: '7KQ2M9XD' } });
    expect(serverHost('https://ipath.example.test/sub')).toBe('ipath.example.test');
  });
});

describe('app version', () => {
  it.each([
    ['0.1.0', '0', false],
    ['0.1.0', '0.1.0', false],
    ['0.1.0', '0.2', true],
    ['1.0.0', '0.9.9', false],
    ['0.9', '0.10', true],
    ['0.1.0', '', false],
  ])('isTooOld_%s_Minimum_%s_Is_%s', (app, minimum, expected) => {
    expect(isTooOld(app, minimum)).toBe(expected);
  });

  it('compareVersions_MissingPartsAreZero', () => {
    expect(compareVersions('1.2', '1.2.0')).toBe(0);
    expect(compareVersions('1.2.1', '1.2')).toBe(1);
  });
});

describe('redeem', () => {
  const answer = (status: number, body?: unknown) => () => Promise.resolve(new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));

  it('redeemCode_Success_ReturnsTokenOnce_AndPostsOnlyToTheApiPairPath', async () => {
    const calls: { url: string; init: RequestInit }[] = [];
    const fetcher = ((url: string, init: RequestInit) => {
      calls.push({ url, init });
      return answer(200, { deviceId: 'd1', token: 'ipd_secret', displayName: 'Test Person' })();
    }) as unknown as typeof fetch;

    const result = await redeemCode('https://ipath.example.test', '7KQ2M9XD', 'Phone', fetcher);

    expect(result).toEqual({ ok: true, paired: { deviceId: 'd1', token: 'ipd_secret', displayName: 'Test Person' } });
    expect(calls).toHaveLength(1);
    expect(calls[0]?.url).toBe('https://ipath.example.test/api/devices/pair');
    expect(calls[0]?.url).not.toContain('7KQ2M9XD');
    expect(calls[0]?.init.credentials).toBe('omit');
    expect(JSON.parse(String(calls[0]?.init.body))).toEqual({ code: '7KQ2M9XD', deviceName: 'Phone' });
  });

  it.each([
    [400, 'invalid'],
    [409, 'limit'],
    [429, 'rateLimited'],
    [500, 'unavailable'],
    [503, 'unavailable'],
  ])('redeemCode_Status_%i_Is_%s', async (status, failure) => {
    expect(await redeemCode('https://x.test', 'AAAAAAAA', 'P', answer(status, { code: 'x' }) as unknown as typeof fetch)).toEqual({ ok: false, failure });
  });

  it('redeemCode_NetworkDown_IsUnreachable_AndAnswerWithoutTokenIsInvalid', async () => {
    const down = (() => Promise.reject(new TypeError('network'))) as unknown as typeof fetch;
    expect(await redeemCode('https://x.test', 'AAAAAAAA', 'P', down)).toEqual({ ok: false, failure: 'unreachable' });
    expect(await redeemCode('https://x.test', 'AAAAAAAA', 'P', answer(200, { deviceId: 'd' }) as unknown as typeof fetch)).toEqual({ ok: false, failure: 'invalidAnswer' });
  });
});

describe('pairing store', () => {
  const pairing: Pairing = { server: 'https://ipath.example.test', token: 'ipd_secret', deviceId: 'd1', accountName: 'Test Person', pairedOn: '2026-11-22T10:00:00Z' };

  it('save_Load_Clear_RoundTripsThroughSecureStorage', async () => {
    const storage = memorySecureStorage();
    expect(await loadPairing(storage)).toBeNull();
    await savePairing(storage, pairing);
    expect(await loadPairing(storage)).toEqual(pairing);
    await clearPairing(storage);
    expect(await loadPairing(storage)).toBeNull();
  });

  it('load_DamagedValueOrEmptyToken_IsNoPairing', async () => {
    const storage = memorySecureStorage();
    await storage.set('pairing', '{not json');
    expect(await loadPairing(storage)).toBeNull();
    await storage.set('pairing', JSON.stringify({ ...pairing, token: '' }));
    expect(await loadPairing(storage)).toBeNull();
  });

  it('load_StorageThatThrows_IsNoPairing', async () => {
    const broken = { get: () => Promise.reject(new Error('keystore')), set: () => Promise.resolve(), remove: () => Promise.resolve() };
    expect(await loadPairing(broken)).toBeNull();
  });
});

describe('authorized fetch', () => {
  it('fetch_ToThePairedServerWithoutTheHeader_GetsIt_OtherHostsNever', async () => {
    const { installAuthorizedFetch } = await import('../../src/session/authorizedFetch');
    const seen: { url: string; headers: Headers; credentials?: RequestCredentials }[] = [];
    const host = { fetch: ((input: RequestInfo | URL, init?: RequestInit) => {
      seen.push({ url: String(input), headers: new Headers(init?.headers), credentials: init?.credentials });
      return Promise.resolve(new Response(null, { status: 204 }));
    }) as typeof fetch };
    const restore = installAuthorizedFetch(host, () => 'https://ipath.example.test', () => ({ Authorization: 'Bearer ipd_x' }));

    await host.fetch('https://ipath.example.test/api/files/1', { headers: { Range: 'bytes=0-9' } });
    await host.fetch('https://ipath.example.test/api/files/2', { headers: { Authorization: 'Bearer own' } });
    await host.fetch('https://other.example.test/api/files/3');
    await host.fetch('https://ipath.example.test.evil.test/api/files/4');

    expect(seen[0]?.headers.get('Authorization')).toBe('Bearer ipd_x');
    expect(seen[0]?.headers.get('Range')).toBe('bytes=0-9');
    expect(seen[0]?.credentials).toBe('omit');
    expect(seen[1]?.headers.get('Authorization')).toBe('Bearer own');
    expect(seen[2]?.headers.get('Authorization')).toBeNull();
    expect(seen[3]?.headers.get('Authorization')).toBeNull();
    restore();
  });
});
