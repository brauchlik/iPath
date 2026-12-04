import { ref, type Ref } from 'vue';
import type { SecureStorage } from '../platform/types';

// "Notifications on this phone" (MOB8): a preference of this phone. It holds no account data, only a switch and whether the phone's permission question was asked once, and it
// lives in the app's secure storage like the rest of the app's state (the web view's own storage is for the chosen language only). On by default; it only counts once the
// phone's permission is granted.
const onKey = 'notices.on';
const askedKey = 'notices.asked';

export interface NoticeSettings {
  enabled: Ref<boolean>;
  // Resolves when the stored values are read (a failed read leaves the defaults).
  ready: Promise<void>;
  setEnabled: (value: boolean) => void;
  asked: () => boolean;
  markAsked: () => void;
}

export function createNoticeSettings(storage: SecureStorage): NoticeSettings {
  const enabled = ref(true);
  let asked = false;
  const ready = (async () => {
    try {
      enabled.value = (await storage.get(onKey)) !== '0';
      asked = (await storage.get(askedKey)) === '1';
    } catch {
      // Unreadable: the defaults (on, not asked) stay.
    }
  })();
  const write = (key: string, value: string) => void storage.set(key, value).catch(() => {});
  return {
    enabled,
    ready,
    setEnabled(value) {
      enabled.value = value;
      write(onKey, value ? '1' : '0');
    },
    asked: () => asked,
    markAsked() {
      asked = true;
      write(askedKey, '1');
    },
  };
}
