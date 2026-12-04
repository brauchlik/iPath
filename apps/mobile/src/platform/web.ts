import { memoryDatabaseHost, memoryFileStore } from './memoryDatabase';
import { browserNetwork } from './network';
import { createQrScanner } from './qrScanner';
import type { DatabaseHost, DeviceUnlock, Lifecycle, LocalNotifier, Platform, PushRegistrar, SecureStorage } from './types';

// Development and tests in a plain browser only: the token lives in memory and is gone with the page. It is never put into localStorage,
// sessionStorage or IndexedDB, so a browser run cannot leave a token behind either. The same holds for the offline copy: an in-memory SQLite
// (sql.js), emptied with the page. The encrypted database itself only exists on the phone.
export function memorySecureStorage(): SecureStorage {
  const values = new Map<string, string>();
  return {
    get: (key) => Promise.resolve(values.get(key) ?? null),
    set: (key, value) => {
      values.set(key, value);
      return Promise.resolve();
    },
    remove: (key) => {
      values.delete(key);
      return Promise.resolve();
    },
  };
}

const lifecycle: Lifecycle = {
  onActiveChange(listener) {
    const handler = () => listener(document.visibilityState === 'visible');
    document.addEventListener('visibilitychange', handler);
    return () => document.removeEventListener('visibilitychange', handler);
  },
};

const standInUnlock: DeviceUnlock = { available: () => Promise.resolve(false), authenticate: () => Promise.resolve(false) };

// A browser shows no system notifications (the stand-in for tests and development): nothing is shown, nothing is asked.
const standInNotifier: LocalNotifier = {
  permission: () => Promise.resolve('unsupported'),
  requestPermission: () => Promise.resolve('unsupported'),
  show: () => Promise.resolve(),
  clear: () => Promise.resolve(),
  onTap: () => () => {},
};

// A browser has no Firebase: registering is refused, which the app treats as "this build has no push".
const standInPush: PushRegistrar = {
  register: () => Promise.reject(new Error('no push in a browser build')),
  unregister: () => Promise.resolve(),
  onToken: () => () => {},
};

function standInDatabase(): DatabaseHost {
  if (!__STANDIN__) {
    return { open: () => Promise.reject(new Error('no database in a browser build')), destroy: () => Promise.resolve() };
  }

  return memoryDatabaseHost(async () => (await import('./sqlJsLoader')).loadSqlJs());
}

export function webPlatform(): Platform {
  return {
    name: 'web',
    deviceName: 'iPath app in a browser',
    secureStorage: memorySecureStorage(),
    qrScanner: createQrScanner(),
    lifecycle,
    database: standInDatabase(),
    files: memoryFileStore(),
    deviceUnlock: standInUnlock,
    notifier: standInNotifier,
    push: standInPush,
    network: browserNetwork,
  };
}
