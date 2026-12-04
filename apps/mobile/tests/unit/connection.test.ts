import { afterEach, describe, expect, it, vi } from 'vitest';
import { configureTransport } from '@ui/api/transport';
import { createConnection } from '../../src/session/connection';
import { savePairing, loadPairing } from '../../src/session/pairingStore';
import { destinationFor } from '../../src/router';
import { memorySecureStorage } from '../../src/platform/web';
import type { Platform } from '../../src/platform/types';
import { testPlatform } from '../helpers/platform';

const server = 'https://ipath.example.test';
const token = 'ipd_test_token_value';

const platformWith = (storage = memorySecureStorage()): Platform => testPlatform({ secureStorage: storage });

interface Call {
  url: string;
  method: string;
  authorization: string | null;
}

// A tiny stand-in for the server: /api/version, /api/account/me and DELETE /api/devices/self.
function fakeServer(options: { minimum?: string; me?: number; meCode?: string; unreachable?: boolean; deleteStatus?: number } = {}) {
  const calls: Call[] = [];
  const handler = (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const url = String(input);
    const headers = new Headers(init?.headers);
    calls.push({ url, method: init?.method ?? 'GET', authorization: headers.get('Authorization') });
    if (options.unreachable) return Promise.reject(new TypeError('offline'));
    const json = (status: number, body: unknown) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
    if (url.endsWith('/api/version')) return json(200, { apiVersion: '1', minimumAppVersion: options.minimum ?? '0' });
    if (url.endsWith('/api/account/me')) {
      return (options.me ?? 200) === 200 ? json(200, { account: { id: 'a1' } }) : json(options.me ?? 200, { code: options.meCode ?? 'Device.Removed' });
    }

    if (url.endsWith('/api/devices/self') && init?.method === 'DELETE') return Promise.resolve(new Response(null, { status: options.deleteStatus ?? 204 }));
    return json(404, {});
  };
  return { calls, handler };
}

async function started(options: Parameters<typeof fakeServer>[0] = {}) {
  const storage = memorySecureStorage();
  await savePairing(storage, { server, token, deviceId: 'd1', accountName: 'Test Person', pairedOn: '2026-11-22T10:00:00Z' });
  const stub = fakeServer(options);
  vi.stubGlobal('fetch', stub.handler);
  const wiped = vi.fn();
  const connection = createConnection({ platform: platformWith(storage), appVersion: '0.1.0', fetcher: stub.handler as unknown as typeof fetch, wipe: wiped });
  await connection.start();
  return { connection, stub, storage, wiped };
}

afterEach(() => {
  vi.unstubAllGlobals();
  configureTransport({});
});

describe('connection', () => {
  it('start_NoPairing_IsUnpaired', async () => {
    const connection = createConnection({ platform: platformWith(), appVersion: '0.1.0', fetcher: fakeServer().handler as unknown as typeof fetch });
    await connection.start();
    expect(connection.kind.value).toBe('unpaired');
  });

  it('start_PairedAndServerAnswers_IsReady_AndEveryCallCarriesTheHeaderNotAUrlToken', async () => {
    const { connection, stub } = await started();

    expect(connection.kind.value).toBe('ready');
    expect(stub.calls.map((c) => c.url)).toEqual([`${server}/api/version`, `${server}/api/account/me`]);
    expect(stub.calls.find((c) => c.url.endsWith('/me'))?.authorization).toBe(`Bearer ${token}`);
    expect(stub.calls.every((c) => !c.url.includes(token))).toBe(true);
  });

  it('start_TokenIsNotKeptInTheReactivePairing', async () => {
    const { connection } = await started();
    expect(connection.pairing.value?.token).toBe('');
    expect(JSON.stringify(connection.pairing.value)).not.toContain(token);
  });

  it.each([
    ['Device.Removed', 'removed'],
    ['Device.Expired', 'expired'],
    ['Device.Refused', 'refused'],
  ])('start_Answer401With_%s_Shows_%s_AndWipesMemory', async (code, kind) => {
    const { connection, wiped } = await started({ me: 401, meCode: code });
    expect(connection.kind.value).toBe(kind);
    expect(wiped).toHaveBeenCalled();
  });

  it('start_RemovedOrExpired_DeletesTheStoredTokenAtOnce_RefusedKeepsIt', async () => {
    const removed = await started({ me: 401, meCode: 'Device.Removed' });
    expect(removed.connection.kind.value).toBe('removed');
    await vi.waitFor(async () => expect(await loadPairing(removed.storage)).toBeNull());
    expect(removed.connection.authHeaders()).toEqual({});

    const refused = await started({ me: 401, meCode: 'Device.Refused' });
    expect(refused.connection.kind.value).toBe('refused');
    expect(await loadPairing(refused.storage)).not.toBeNull();
    expect(refused.connection.authHeaders()).toEqual({ Authorization: `Bearer ${token}` });
  });

  it('start_401WithoutACode_IsRefusedNotRemoved', async () => {
    const { connection } = await started({ me: 401, meCode: '' });
    expect(connection.kind.value).toBe('refused');
  });

  it('removeFromPhone_ServerReachable_RemovesTheDeviceThereAndForgetsHere', async () => {
    const { connection, stub, storage } = await started({ minimum: '9.0.0' });
    expect(connection.kind.value).toBe('tooOld');

    await connection.removeFromPhone();

    expect(stub.calls.some((c) => c.method === 'DELETE' && c.url.endsWith('/api/devices/self'))).toBe(true);
    expect(await loadPairing(storage)).toBeNull();
    expect(connection.kind.value).toBe('unpaired');
  });

  it('removeFromPhone_ServerGone_StillForgetsHere', async () => {
    const { storage } = await started();
    const offline = createConnection({ platform: platformWith(storage), appVersion: '0.1.0', fetcher: (() => Promise.reject(new TypeError('offline'))) as unknown as typeof fetch });
    await offline.start();
    expect(offline.kind.value).toBe('unreachable');

    await offline.removeFromPhone();

    expect(await loadPairing(storage)).toBeNull();
    expect(offline.kind.value).toBe('unpaired');
  });

  it('start_ServerWantsANewerApp_IsTooOld', async () => {
    const { connection } = await started({ minimum: '0.2.0' });
    expect(connection.kind.value).toBe('tooOld');
    expect(connection.minimumVersion.value).toBe('0.2.0');
  });

  it('start_TermsRequired_IsTerms', async () => {
    const { connection } = await started({ me: 403, meCode: 'Account.TermsRequired' });
    expect(connection.kind.value).toBe('terms');
  });

  it('start_NetworkDown_IsUnreachable_AndRetryRecovers', async () => {
    const down = await started({ unreachable: true });
    expect(down.connection.kind.value).toBe('unreachable');

    const up = fakeServer();
    vi.stubGlobal('fetch', up.handler);
    const connection = createConnection({ platform: platformWith(down.storage), appVersion: '0.1.0', fetcher: up.handler as unknown as typeof fetch });
    await connection.start();
    expect(connection.kind.value).toBe('ready');
  });

  it('unpair_CallsDeleteSelfWithTheHeader_AndWipesStorageAndMemory', async () => {
    const { connection, stub, storage, wiped } = await started();

    const outcome = await connection.unpair();

    expect(outcome).toBe('done');
    const call = stub.calls.find((c) => c.method === 'DELETE');
    expect(call).toEqual({ url: `${server}/api/devices/self`, method: 'DELETE', authorization: `Bearer ${token}` });
    expect(await loadPairing(storage)).toBeNull();
    expect(connection.kind.value).toBe('unpaired');
    expect(wiped).toHaveBeenCalled();
  });

  it('unpair_ServerUnreachable_KeepsThePairing_UntilTheLocalOnlyChoice', async () => {
    const { connection, storage } = await started();
    vi.stubGlobal('fetch', () => Promise.reject(new TypeError('offline')));
    const offline = createConnection({ platform: platformWith(storage), appVersion: '0.1.0', fetcher: (() => Promise.reject(new TypeError('offline'))) as unknown as typeof fetch });
    await offline.start();

    expect(await offline.unpair()).toBe('unreachable');
    expect(await loadPairing(storage)).not.toBeNull();
    await offline.forgetLocally();
    expect(await loadPairing(storage)).toBeNull();
    expect(connection.kind.value).toBe('ready');
  });

  it('unpair_DeadToken401_CountsAsDone', async () => {
    const { connection, storage } = await started({ deleteStatus: 401 });
    expect(await connection.unpair()).toBe('done');
    expect(await loadPairing(storage)).toBeNull();
  });
});

describe('destinationFor', () => {
  it.each([
    ['starting', '/home', null],
    ['unpaired', '/home', '/pair'],
    ['unpaired', '/pair', null],
    ['ready', '/', '/home'],
    ['ready', '/pair', '/home'],
    ['ready', '/status/removed', '/home'],
    ['ready', '/cases/1', null],
    ['removed', '/home', '/status/removed'],
    ['removed', '/status/removed', null],
    ['expired', '/cases/1', '/status/expired'],
    ['tooOld', '/home', '/status/tooOld'],
    ['terms', '/home', '/status/terms'],
    ['unreachable', '/home', '/status/unreachable'],
    ['refused', '/home', '/status/refused'],
  ] as const)('destinationFor_%s_At_%s_Is_%s', (kind, path, expected) => {
    expect(destinationFor(kind, path)).toBe(expected);
  });
});

describe('the offline copy (MOB3)', () => {
  async function pairedWith(options: Parameters<typeof fakeServer>[0], hooks: Partial<Parameters<typeof createConnection>[0]>) {
    const storage = memorySecureStorage();
    await savePairing(storage, { server, token, deviceId: 'd1', accountName: 'Test Person', pairedOn: '2026-11-22T10:00:00Z' });
    const stub = fakeServer(options);
    vi.stubGlobal('fetch', stub.handler);
    const connection = createConnection({ platform: platformWith(storage), appVersion: '0.2.0', fetcher: stub.handler as unknown as typeof fetch, ...hooks });
    await connection.start();
    return { connection, storage };
  }

  it('start_opensTheCopyForThePairedDevice', async () => {
    const onPaired = vi.fn().mockResolvedValue(undefined);
    await pairedWith({}, { onPaired });
    expect(onPaired).toHaveBeenCalledWith('d1');
  });

  it('start_serverUnreachableButAReadableCopy_isReadyOffline', async () => {
    const { connection } = await pairedWith({ unreachable: true }, { canWorkOffline: () => true });
    expect(connection.kind.value).toBe('ready');
  });

  it('start_serverUnreachableAndNoCopy_isStillUnreachable', async () => {
    const { connection } = await pairedWith({ unreachable: true }, { canWorkOffline: () => false });
    expect(connection.kind.value).toBe('unreachable');
  });

  it.each(['Device.Removed', 'Device.Expired'])('start_%s_wipesTheDataAndThePairing', async (code) => {
    const wipeData = vi.fn().mockResolvedValue(undefined);
    const lockData = vi.fn();
    await pairedWith({ me: 401, meCode: code }, { wipeData, lockData });
    expect(wipeData).toHaveBeenCalled();
    expect(lockData).not.toHaveBeenCalled();
  });

  it('start_deviceRefused_locksButDoesNotWipe_andKeepsThePairing', async () => {
    const wipeData = vi.fn().mockResolvedValue(undefined);
    const lockData = vi.fn();
    const { storage } = await pairedWith({ me: 401, meCode: 'Device.Refused' }, { wipeData, lockData });
    expect(lockData).toHaveBeenCalled();
    expect(wipeData).not.toHaveBeenCalled();
    expect(await loadPairing(storage)).not.toBeNull();
  });

  it('start_401WithoutACode_neitherLocksNorWipes', async () => {
    const wipeData = vi.fn().mockResolvedValue(undefined);
    const lockData = vi.fn();
    await pairedWith({ me: 401, meCode: '' }, { wipeData, lockData });
    expect(lockData).not.toHaveBeenCalled();
    expect(wipeData).not.toHaveBeenCalled();
  });

  it('removeFromPhone_wipesTheData', async () => {
    const wipeData = vi.fn().mockResolvedValue(undefined);
    const { connection } = await pairedWith({}, { wipeData });
    await connection.removeFromPhone();
    expect(wipeData).toHaveBeenCalled();
  });

  it('forgetLocally_wipesTheDataBeforeTheAppIsUnpaired', async () => {
    const order: string[] = [];
    const { connection } = await pairedWith({}, { wipeData: () => { order.push('wipe'); return Promise.resolve(); } });
    await connection.forgetLocally();
    order.push(connection.kind.value);
    expect(order).toEqual(['wipe', 'unpaired']);
  });
});

describe('a wipe that was cut short (MOB3 review)', () => {
  it('start_noStoredPairing_wipesWhatIsLeft', async () => {
    const wipeData = vi.fn().mockResolvedValue(undefined);
    const connection = createConnection({ platform: platformWith(), appVersion: '0.2.1', fetcher: fakeServer().handler as unknown as typeof fetch, wipeData });
    await connection.start();
    expect(wipeData).toHaveBeenCalledTimes(1);
    expect(connection.kind.value).toBe('unpaired');
  });
});
