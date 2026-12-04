import { watch } from 'vue';
import type { Router } from 'vue-router';
import { postComment } from '@ui/api/content';
import { fetchAuthorized, setMediaCache } from '@ui/api/transport';
import { forgetListStates } from '@ui/content/caseList';
import { clearDrafts, setDraftOwner } from '@ui/content/commentDrafts';
import { forgetLive } from '@ui/content/liveUpdates';
import { isTaskKind } from '@ui/content/taskText';
import { setReadHiddenCases, useGroups } from '@ui/content/useGroups';
import { forgetNotifications, useNotifications } from '@ui/notifications/useNotifications';
import { useSession } from '@ui/session/useSession';
import { dismissBanner } from './live/banner';
import { createLiveService } from './live/service';
import { createLocalNotices } from './notices/localNotices';
import { openPath } from './notices/screen';
import { createNoticeSettings } from './notices/settings';
import { pushApi } from './notices/pushApi';
import { createPushRegistration } from './notices/pushRegistration';
import { noticeChannelName, noticeWords } from './notices/words';
import { createOfflineManager } from './offline/manager';
import { sendWith } from './offline/outbox';
import { postSync } from './offline/syncApi';
import { createPlatform } from './platform';
import { installAuthorizedFetch } from './session/authorizedFetch';
import { createConnection } from './session/connection';

export const platform = createPlatform();

// "Notifications on this phone" and the local notifications the live stream's new bell rows cause (notices/localNotices.ts).
export const noticeSettings = createNoticeSettings(platform.secureStorage);
let inFront = typeof document === 'undefined' || document.visibilityState !== 'hidden';
export const notices = createLocalNotices({
  notifier: platform.notifier,
  settings: noticeSettings,
  inFront: () => inFront,
  // The bell list shows every kind of row; My tasks shows the task rows.
  onScreenFor: (cls) => openPath.value === '/notifications' || ((cls === 'task' || cls === 'taskUpdate') && openPath.value === '/tasks'),
  words: noticeWords,
  channelName: noticeChannelName,
});

// Push with the app closed (PUSH1), optional: the phone's Firebase token goes to the server only when the server says it uses push and the phone's permission is granted.
export const pushRegistration = createPushRegistration({
  push: platform.push,
  notifier: platform.notifier,
  storage: platform.secureStorage,
  api: pushApi,
  enabled: () => noticeSettings.enabled.value,
  ready: () => noticeSettings.ready,
});

// The app never reads the hidden cases (a device token may not).
setReadHiddenCases(false);

let stopLive: () => void = () => {};

// Everything of the account that lives in memory, gone when the pairing ends (unpair, removed, expired) or the server refuses the device.
function wipe() {
  stopLive();
  useGroups().forget();
  forgetLive();
  forgetListStates();
  useSession().forget();
  clearDrafts();
  setDraftOwner(null);
  dismissBanner();
  forgetNotifications();
  notices.forget();
  void pushRegistration.forget();
}

// The phone's copy: database, sync, outbox, locks (offline/manager.ts).
export const manager = createOfflineManager({
  platform,
  call: postSync,
  sendComment: sendWith(postComment),
  endPairing: () => connection.forgetLocally(),
  fetchPicture: (path) => fetchAuthorized(path).then((response) => response.blob()).catch(() => null),
});

setMediaCache({
  get: (path) => (manager.readable.value && manager.images ? manager.images.get(path) : Promise.resolve(null)),
  put: (path, blob) => {
    if (manager.readable.value) void manager.images?.put(path, blob);
  },
  forget: (path) => (manager.readable.value && manager.images ? manager.images.remove(path) : undefined),
});

export const connection = createConnection({
  platform,
  appVersion: __APP_VERSION__,
  wipe,
  onPaired: (deviceId) => manager.bind(deviceId),
  wipeData: () => manager.wipeData(),
  lockData: () => void manager.lockRefused(),
  canWorkOffline: () => {
    // A locked copy counts too: the lock screen explains and offers the connection, "No connection" would not.
    const usable = manager.hasCopy.value;
    if (usable) manager.markReachable(false);
    return usable;
  },
});

export async function startServices(router: Router): Promise<void> {
  installAuthorizedFetch(window, () => connection.server.value, connection.authHeaders);
  // Test builds only: the reason a picture is not shown, on its tile and in the settings (the branch is false in the production build, so the chunk is not built).
  if (__DEBUG_TOOLS__) (await import('./diagnostics/pictureDiagnostics')).installPictureDiagnostics();
  const service = createLiveService(connection.kind, platform.lifecycle, () => void connection.check(), {
    onCase: (kind, caseId) => void manager.onLiveEvent(kind, caseId),
    onCountsReset: () => manager.onCountsReset(),
    onReconnect: () => {
      void manager.requestSync('network');
      void useNotifications().refreshCount();
    },
    onCount: (counts) => {
      useNotifications().unread.value = counts;
    },
    onNotification: (row) => {
      // A task row changes "n tasks waiting for me"; the stream's count may come later, so ask now (as the web bell does).
      if (isTaskKind(row.kind)) void useNotifications().refreshCount();
      notices.rowArrived(row);
    },
    onStreamState: (state) => {
      // The permission question (asked once) comes first; push registers after it, when the phone allowed notifications.
      if (state === 'open') void notices.streamUp().then(() => pushRegistration.ensure());
    },
  });
  stopLive = service.stop;

  // Sync triggers (mobile plan section 6): the app opens, comes to the front, the network returns (in the manager), a live event names a case, the
  // person pulls to refresh, a comment is written. The scheduler merges them and backs off after a 429.
  watch(connection.kind, (kind) => {
    if (kind === 'ready') {
      void manager.requestSync('open');
      void pushRegistration.ensure();
    }
  });
  watch(noticeSettings.enabled, () => {
    if (connection.kind.value === 'ready') void pushRegistration.ensure();
  });
  // Tapping a local notification opens the notification list (the app is in front then).
  platform.notifier.onTap(() => void router.push('/notifications'));
  platform.lifecycle.onActiveChange((active) => {
    inFront = active;
    if (active) void notices.cameToFront();
    manager.onActive(active);
    if (active && connection.kind.value === 'ready') {
      void manager.requestSync('foreground');
      void pushRegistration.ensure();
    }
  });
  setInterval(() => void manager.tick(), 60_000);

  await manager.finishPendingWipe();
  await connection.start();
}
