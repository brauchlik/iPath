import type { SecureStorage } from '../platform/types';

// Everything the app keeps about its pairing, in one value in secure storage (Keystore on Android). The token is read once at start and held
// in memory; nothing here ever goes into the web view's storage.
export interface Pairing {
  server: string;
  token: string;
  deviceId: string;
  accountName: string | null;
  pairedOn: string;
}

const key = 'pairing';

export async function loadPairing(storage: SecureStorage): Promise<Pairing | null> {
  let raw: string | null;
  try {
    raw = await storage.get(key);
  } catch {
    return null;
  }

  if (!raw) return null;
  try {
    const value = JSON.parse(raw) as Partial<Pairing>;
    if (typeof value.server === 'string' && typeof value.token === 'string' && typeof value.deviceId === 'string' && value.token !== '') {
      return {
        server: value.server,
        token: value.token,
        deviceId: value.deviceId,
        accountName: typeof value.accountName === 'string' ? value.accountName : null,
        pairedOn: typeof value.pairedOn === 'string' ? value.pairedOn : '',
      };
    }
  } catch {
    // A damaged value is the same as none: the person pairs again.
  }

  return null;
}

export const savePairing = (storage: SecureStorage, pairing: Pairing) => storage.set(key, JSON.stringify(pairing));

export const clearPairing = (storage: SecureStorage) => storage.remove(key);
