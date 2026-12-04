import { LocalNotifications } from '@capacitor/local-notifications';
import type { LocalNotice, LocalNotifier, NoticePermission } from './types';

// The one channel of the app's notifications. Importance 3 (default: sound, no pop-up over other apps), lock-screen visibility "private": the phone hides the
// content on a locked screen. The text carries only a kind and a count anyway (ADR 0001).
const channelId = 'ipath-news';
const privateOnLockScreen = 0;
let channelFor: string | null = null;

function mapped(display: string): NoticePermission {
  if (display === 'granted' || display === 'denied') return display;
  return 'prompt';
}

async function ensureChannel(name: string): Promise<void> {
  if (channelFor === name) return;
  // Creating a channel again with the same id only updates its name.
  await LocalNotifications.createChannel({ id: channelId, name, importance: 3, visibility: privateOnLockScreen });
  channelFor = name;
}

// Local notifications through @capacitor/local-notifications. Nothing is scheduled for later (no exact alarms, no boot receiver): a notification is shown at once.
export const capacitorNotifier: LocalNotifier = {
  async permission() {
    try {
      return mapped((await LocalNotifications.checkPermissions()).display);
    } catch {
      return 'unsupported';
    }
  },
  async requestPermission() {
    try {
      return mapped((await LocalNotifications.requestPermissions()).display);
    } catch {
      return 'unsupported';
    }
  },
  async show(notice: LocalNotice) {
    await ensureChannel(notice.channelName);
    // No `schedule`: the plugin shows it at once. `isExactNotification: false` is required: the option defaults to true, and on Android 12 and later the plugin then opens the
    // system "Alarms & reminders" screen first, for a permission the manifest removes (it can never be granted) and an immediate notification does not need.
    await LocalNotifications.schedule({ notifications: [{ id: notice.id, title: notice.title, body: notice.body, channelId, isExactNotification: false }] });
  },
  async clear() {
    try {
      await LocalNotifications.removeAllDeliveredNotifications();
    } catch {
      // Nothing to remove, or the phone refused: the notifications go away by themselves when swiped.
    }
  },
  onTap(listener) {
    const handle = LocalNotifications.addListener('localNotificationActionPerformed', () => listener());
    return () => void handle.then((h) => h.remove());
  },
};
