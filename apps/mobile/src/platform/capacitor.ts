import { SecureStorage as KeystoreStorage } from '@aparajita/capacitor-secure-storage';
import { App } from '@capacitor/app';
import { Capacitor } from '@capacitor/core';
import { capacitorDeviceUnlock } from './deviceUnlock';
import { capacitorFileStore } from './fileStore';
import { capacitorNotifier } from './localNotifier';
import { capacitorPush } from './pushRegistrar';
import { browserNetwork } from './network';
import { createQrScanner } from './qrScanner';
import { sqlcipherHost } from './sqliteDatabase';
import type { Lifecycle, Platform, SecureStorage } from './types';

// Keystore-backed on Android (AES-GCM with a key of the Android Keystore), Keychain on iOS; never the web view's storage.
// The plugin refuses to run without a key prefix.
let prefix: Promise<void> | null = null;
const ready = () => (prefix ??= KeystoreStorage.setKeyPrefix('ipath_'));

const secureStorage: SecureStorage = {
  async get(key) {
    await ready();
    const value = await KeystoreStorage.get(key, false);
    return typeof value === 'string' ? value : null;
  },
  async set(key, value) {
    await ready();
    await KeystoreStorage.set(key, value, false);
  },
  async remove(key) {
    await ready();
    await KeystoreStorage.remove(key, false);
  },
};

const lifecycle: Lifecycle = {
  onActiveChange(listener) {
    const handle = App.addListener('appStateChange', (state) => listener(state.isActive));
    return () => void handle.then((h) => h.remove());
  },
};

export function capacitorPlatform(): Platform {
  const name = Capacitor.getPlatform() === 'ios' ? 'ios' : 'android';
  return {
    name,
    deviceName: name === 'ios' ? 'iPath app on iOS' : 'iPath app on Android',
    secureStorage,
    qrScanner: createQrScanner(),
    lifecycle,
    database: sqlcipherHost(),
    files: capacitorFileStore,
    deviceUnlock: capacitorDeviceUnlock,
    notifier: capacitorNotifier,
    push: capacitorPush,
    network: browserNetwork,
  };
}
