import { PushNotifications } from '@capacitor/push-notifications';
import type { PushRegistrar } from './types';

// @capacitor/push-notifications used for one thing: the phone's Firebase registration token. The plugin's own display of messages is not used (the app sends data-only
// messages, and its own native service shows them by kind only), and no listener for received messages is added here. A build without google-services.json has no Firebase:
// `register` then rejects (or the plugin reports a registration error), and the app carries on without push.
const listeners = new Set<(token: string) => void>();
let handles: Promise<unknown>[] | null = null;

function listen() {
  if (handles) return;
  handles = [
    PushNotifications.addListener('registration', (event) => {
      for (const listener of listeners) listener(event.value);
    }),
    // Ignored on purpose: the error text can name the project; the app only learns "no token".
    PushNotifications.addListener('registrationError', () => undefined),
  ];
}

export const capacitorPush: PushRegistrar = {
  async register() {
    listen();
    await PushNotifications.register();
  },
  async unregister() {
    try {
      await PushNotifications.unregister();
    } catch {
      // No Firebase in this build, or nothing to give back.
    }
  },
  onToken(listener) {
    listen();
    listeners.add(listener);
    return () => void listeners.delete(listener);
  },
};
