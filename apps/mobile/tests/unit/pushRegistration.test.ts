import { describe, expect, it, vi } from 'vitest';
import { memorySecureStorage } from '../../src/platform/web';
import type { PushRegistrar } from '../../src/platform/types';
import type { PushApi } from '../../src/notices/pushApi';
import { createPushRegistration } from '../../src/notices/pushRegistration';

// PUSH1: when the phone asks Firebase for its token and hands it to the server. The plugin and the server are fakes.
function fakes(over: { uses?: boolean | null; granted?: boolean; enabled?: boolean; put?: 'stored' | 'off' | 'failed'; registerFails?: boolean } = {}) {
  const tokenListeners: ((token: string) => void)[] = [];
  const calls: string[] = [];
  const push: PushRegistrar = {
    register: () => {
      calls.push('register');
      return over.registerFails ? Promise.reject(new Error('no firebase')) : Promise.resolve();
    },
    unregister: () => {
      calls.push('unregister');
      return Promise.resolve();
    },
    onToken: (listener) => {
      tokenListeners.push(listener);
      return () => tokenListeners.splice(tokenListeners.indexOf(listener), 1);
    },
  };
  const api: PushApi = {
    serverUsesPush: () => {
      calls.push('uses');
      return Promise.resolve(over.uses === undefined ? true : over.uses);
    },
    putToken: (token) => {
      calls.push(`put:${token}`);
      return Promise.resolve(over.put ?? 'stored');
    },
    clearToken: () => {
      calls.push('clear');
      return Promise.resolve();
    },
  };
  const storage = memorySecureStorage();
  const registration = createPushRegistration({
    push,
    notifier: { permission: () => Promise.resolve(over.granted === false ? 'prompt' : 'granted') },
    storage,
    api,
    enabled: () => over.enabled !== false,
  });
  return { registration, calls, storage, emit: (token: string) => tokenListeners.forEach((l) => l(token)) };
}

const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('push registration', () => {
  it('ensure_SwitchTurnedOffDuringARun_IsNotLost_TheRunGoesOnceMore', async () => {
    let on = true;
    const storage = memorySecureStorage();
    await storage.set('push.registered', '1');
    const calls: string[] = [];
    const registration = createPushRegistration({
      push: { register: () => (calls.push('register'), Promise.resolve()), unregister: () => (calls.push('unregister'), Promise.resolve()), onToken: () => () => {} },
      notifier: { permission: () => Promise.resolve('granted') },
      storage,
      api: {
        // The run is waiting for the server when the person switches notifications off and the switch's own call arrives.
        serverUsesPush: async () => {
          await settle();
          on = false;
          return true;
        },
        putToken: () => Promise.resolve('stored'),
        clearToken: () => (calls.push('clear'), Promise.resolve()),
      },
      enabled: () => on,
    });

    const first = registration.ensure();
    await registration.ensure();
    await first;
    await settle();
    await settle();

    expect(calls).toEqual(['register', 'unregister', 'clear']);
  });

  it('ensure_ServerUsesPushAndPermissionGranted_RegistersAndSendsTheTokenOnce', async () => {
    const f = fakes();
    await f.registration.ensure();
    expect(f.calls).toEqual(['uses', 'register']);
    f.emit('tok-1');
    f.emit('tok-1');
    await settle();
    expect(f.calls.filter((c) => c.startsWith('put:'))).toEqual(['put:tok-1']);
    expect(await f.storage.get('push.registered')).toBe('1');
    f.emit('tok-2');
    await settle();
    expect(f.calls.filter((c) => c.startsWith('put:'))).toEqual(['put:tok-1', 'put:tok-2']);
  });

  it('ensure_ServerDoesNotUsePush_NeverContactsFirebase', async () => {
    const f = fakes({ uses: false });
    await f.registration.ensure();
    expect(f.calls).toEqual(['uses']);
  });

  it('ensure_ServerSwitchedPushOffAfterwards_GivesTheTokenBack', async () => {
    const f = fakes();
    await f.registration.ensure();
    f.emit('tok-1');
    await settle();
    const off = fakes({ uses: false });
    await off.storage.set('push.registered', '1');
    await off.registration.ensure();
    expect(off.calls).toEqual(['uses', 'unregister', 'clear']);
    expect(await off.storage.get('push.registered')).toBeNull();
  });

  it('ensure_PermissionNotGranted_NothingAskedNothingCalled', async () => {
    const f = fakes({ granted: false });
    await f.registration.ensure();
    expect(f.calls).toEqual([]);
  });

  it('ensure_NotificationsSwitchedOff_ClearsAnEarlierRegistrationAndStaysQuiet', async () => {
    const quiet = fakes({ enabled: false });
    await quiet.registration.ensure();
    expect(quiet.calls).toEqual([]);
    const had = fakes({ enabled: false });
    await had.storage.set('push.registered', '1');
    await had.registration.ensure();
    expect(had.calls).toEqual(['unregister', 'clear']);
  });

  it('ensure_BuildWithoutFirebase_RegisterRejects_NothingElseHappens', async () => {
    const f = fakes({ registerFails: true });
    await expect(f.registration.ensure()).resolves.toBeUndefined();
    await settle();
    expect(f.calls).toEqual(['uses', 'register']);
    expect(await f.storage.get('push.registered')).toBeNull();
  });

  it('token_ServerSaysPushIsOff_TheTokenIsGivenBackAtOnce', async () => {
    const f = fakes({ put: 'off' });
    await f.registration.ensure();
    f.emit('tok-1');
    await settle();
    expect(f.calls.slice(-2)).toEqual(['unregister', 'clear']);
    expect(await f.storage.get('push.registered')).toBeNull();
  });

  it('token_ServerFailed_NothingIsRememberedAndTheNextEnsureTriesAgain', async () => {
    const f = fakes({ put: 'failed' });
    await f.registration.ensure();
    f.emit('tok-1');
    await settle();
    expect(await f.storage.get('push.registered')).toBeNull();
    f.emit('tok-1');
    await settle();
    expect(f.calls.filter((c) => c === 'put:tok-1')).toHaveLength(2);
  });

  it('forget_AfterUnpair_GivesTheFirebaseTokenBackWithoutCallingTheServer', async () => {
    const f = fakes();
    await f.registration.ensure();
    f.emit('tok-1');
    await settle();
    f.calls.length = 0;
    await f.registration.forget();
    expect(f.calls).toEqual(['unregister']);
    expect(await f.storage.get('push.registered')).toBeNull();
  });

  it('the token is never written to storage, only the flag', async () => {
    const f = fakes();
    await f.registration.ensure();
    f.emit('secret-token-value');
    await settle();
    const stored = vi.fn();
    for (const key of ['push.registered', 'push.token', 'token']) stored(await f.storage.get(key));
    expect(JSON.stringify(stored.mock.calls)).not.toContain('secret-token-value');
  });
});
