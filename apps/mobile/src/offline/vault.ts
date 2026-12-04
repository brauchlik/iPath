import type { SecureStorage } from '../platform/types';

// Images are files in the app's private folder, and the folder is not encrypted by the system on every phone, so each file is sealed with
// AES-256-GCM before it is written. The key is made on first use and kept in secure storage (Keystore / Keychain), never in the web view's storage.
// A file is: 12 random bytes (the nonce), then the ciphertext of [1 byte length of the content type][content type][picture bytes].
const keyName = 'imagekey';

const hex = (bytes: Uint8Array) => Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
const unhex = (text: string) => Uint8Array.from(text.match(/../g) ?? [], (h) => parseInt(h, 16));

export interface Vault {
  seal: (bytes: Uint8Array, contentType: string) => Promise<Uint8Array>;
  open: (sealed: Uint8Array) => Promise<{ bytes: Uint8Array; contentType: string } | null>;
  forgetKey: () => Promise<void>;
}

export function createVault(storage: SecureStorage): Vault {
  let key: Promise<CryptoKey> | null = null;

  async function load(): Promise<CryptoKey> {
    let stored = await storage.get(keyName);
    if (!stored) {
      stored = hex(crypto.getRandomValues(new Uint8Array(32)));
      await storage.set(keyName, stored);
    }

    return crypto.subtle.importKey('raw', unhex(stored) as BufferSource, 'AES-GCM', false, ['encrypt', 'decrypt']);
  }

  return {
    async seal(bytes, contentType) {
      key ??= load();
      const type = new TextEncoder().encode(contentType.slice(0, 100));
      const plain = new Uint8Array(1 + type.length + bytes.length);
      plain[0] = type.length;
      plain.set(type, 1);
      plain.set(bytes, 1 + type.length);
      const nonce = crypto.getRandomValues(new Uint8Array(12));
      const cipher = new Uint8Array(await crypto.subtle.encrypt({ name: 'AES-GCM', iv: nonce }, await key, plain as BufferSource));
      const out = new Uint8Array(12 + cipher.length);
      out.set(nonce, 0);
      out.set(cipher, 12);
      return out;
    },
    async open(sealed) {
      try {
        key ??= load();
        const plain = new Uint8Array(await crypto.subtle.decrypt({ name: 'AES-GCM', iv: sealed.slice(0, 12) as BufferSource }, await key, sealed.slice(12) as BufferSource));
        const length = plain[0] ?? 0;
        return { contentType: new TextDecoder().decode(plain.slice(1, 1 + length)), bytes: plain.slice(1 + length) };
      } catch {
        return null;
      }
    },
    async forgetKey() {
      key = null;
      await storage.remove(keyName);
    },
  };
}
