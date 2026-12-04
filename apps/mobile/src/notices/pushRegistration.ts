import type { LocalNotifier, PushRegistrar, SecureStorage } from '../platform/types';
import type { PushApi } from './pushApi';

// Push with the app closed (PUSH1), optional. This decides when the phone asks Firebase for its token and hands the token to the server; nothing else. Rules:
// - Nothing happens unless the server says it uses push (GET /api/devices/self: pushOn). With push off the phone never contacts Firebase.
// - The phone's notification permission is the MOB8 one (asked once, by the live notices): without "granted" nothing is registered, and nothing is asked here.
// - "Notifications on this phone" off: the token is cleared (server and Firebase).
// - A build without Firebase (no google-services.json): register() rejects; the app carries on as before, the banner and the local notifications stay.
// - The token goes to the server only; it is never shown, logged or kept anywhere but Firebase's own storage. Only a flag "a token was registered" lives in the app's secure storage.
const registeredKey = 'push.registered';

export interface PushDeps {
  push: PushRegistrar;
  notifier: Pick<LocalNotifier, 'permission'>;
  storage: SecureStorage;
  api: PushApi;
  // "Notifications on this phone" (MOB8 settings).
  enabled: () => boolean;
  // Resolves when the stored settings are read (the switch defaults to "on" until then).
  ready?: () => Promise<void>;
}

export function createPushRegistration(deps: PushDeps) {
  let sentThisRun: string | null = null;
  let inFlight: string | null = null;
  let stopListening: (() => void) | null = null;
  let running = false;
  // A call that arrives while a run is going (the switch turned off meanwhile) is not lost: the run goes once more when it ends.
  let again = false;

  const flagged = async () => (await deps.storage.get(registeredKey).catch(() => null)) === '1';
  const setFlag = (on: boolean) => (on ? deps.storage.set(registeredKey, '1') : deps.storage.remove(registeredKey)).catch(() => undefined);

  async function giveUp() {
    sentThisRun = null;
    await deps.push.unregister();
    await deps.api.clearToken().catch(() => undefined);
    await setFlag(false);
  }

  async function onToken(token: string) {
    // The same token in the same run is sent once (Firebase repeats it on every register).
    if (token === sentThisRun || token === inFlight) return;
    inFlight = token;
    const outcome = await deps.api.putToken(token).catch(() => 'failed' as const);
    inFlight = null;
    if (outcome === 'stored') {
      sentThisRun = token;
      await setFlag(true);
    } else if (outcome === 'off') {
      await giveUp();
    }
  }

  const api = {
    // Called when the connection is ready, when the app comes to the front, after the permission question and when the switch changes. Safe to call often; one run at a time.
    async ensure(): Promise<void> {
      if (running) {
        again = true;
        return;
      }

      running = true;
      try {
        await deps.ready?.();
        if (!deps.enabled()) {
          if (await flagged()) await giveUp();
          return;
        }

        if ((await deps.notifier.permission()) !== 'granted') return;
        const uses = await deps.api.serverUsesPush();
        if (uses === null) return;
        if (!uses) {
          if (await flagged()) await giveUp();
          return;
        }

        stopListening ??= deps.push.onToken((token) => void onToken(token));
        try {
          await deps.push.register();
        } catch {
          // This build has no Firebase: no push, nothing else changes.
        }
      } finally {
        running = false;
        if (again) {
          again = false;
          void api.ensure();
        }
      }
    },

    // The pairing ended (unpair, removed, expired, forgotten): the phone gives its Firebase token back. The server's row goes with the device (a removed device loses its token).
    async forget(): Promise<void> {
      stopListening?.();
      stopListening = null;
      sentThisRun = null;
      if (await flagged()) {
        await deps.push.unregister();
        await setFlag(false);
      }
    },
  };
  return api;
}

export type PushRegistration = ReturnType<typeof createPushRegistration>;
