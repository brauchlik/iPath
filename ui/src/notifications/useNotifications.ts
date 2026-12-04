import { ref } from 'vue';
import {
  deleteMessage, getNotifications, getUnreadCount, markAllNotificationsRead, markNotificationRead,
} from '../api/notifications';
import type { AppNotification, NotificationFilter, UnreadCount } from '../api/types';
import { isTaskKind } from '../content/taskText';
import { forgetLive, handleLiveEvent, handleLiveReconnect, isStreamOpen, refreshSnapshot, setStreamState } from '../content/liveUpdates';
import { openSharedLiveStream } from './liveStream';
import { startPolling } from './poller';

// One state for the bell: the unread counts (live by SSE, polled as the fallback), the list of the open panel with "Load more", and
// the item that just arrived live (the bell pulses and a note shows it for a moment).
const empty: UnreadCount = { total: 0, messages: 0, cases: 0 };
const unread = ref<UnreadCount>({ ...empty });
const items = ref<AppNotification[]>([]);
const nextCursor = ref<string | null>(null);
const filter = ref<NotificationFilter>('All');
const loadState = ref<'idle' | 'loading' | 'ready' | 'error'>('idle');
const loadingMore = ref(false);
const arrived = ref<AppNotification | null>(null);
const arrivals = ref(0);
let stopPolling: (() => void) | null = null;
let stopLive: (() => void) | null = null;
let users = 0;
let owner: string | null = null;
let closing: ReturnType<typeof setTimeout> | undefined;

async function refreshCount() {
  const result = await getUnreadCount();
  if (result.ok) unread.value = result.data;
}

async function load(next: NotificationFilter = filter.value) {
  filter.value = next;
  loadState.value = 'loading';
  const result = await getNotifications(next);
  if (filter.value !== next) return;
  if (!result.ok) {
    loadState.value = 'error';
    return;
  }

  items.value = result.data.items;
  nextCursor.value = result.data.nextCursor;
  loadState.value = 'ready';
}

async function loadMore() {
  const cursor = nextCursor.value;
  if (!cursor || loadingMore.value) return;
  const shown = filter.value;
  loadingMore.value = true;
  const result = await getNotifications(shown, cursor);
  loadingMore.value = false;
  if (!result.ok || filter.value !== shown || nextCursor.value !== cursor) return;
  const known = new Set(items.value.map((n) => n.id));
  items.value = [...items.value, ...result.data.items.filter((n) => !known.has(n.id))];
  nextCursor.value = result.data.nextCursor;
}

async function markRead(item: AppNotification) {
  if (item.read) return;
  const result = await markNotificationRead(item.id);
  if (!result.ok) return;
  item.read = true;
  await refreshCount();
}

async function markAll() {
  const result = await markAllNotificationsRead(filter.value);
  if (!result.ok) return;
  for (const item of items.value) item.read = true;
  await refreshCount();
}

async function remove(item: AppNotification) {
  const result = await deleteMessage(item.id);
  if (!result.ok) return false;
  items.value = items.value.filter((n) => n.id !== item.id);
  await refreshCount();
  return true;
}

// A new row of the signed-in account: its content comes from the list (the stream carries the id only), so the read-time rules of the
// list apply to the note as well. A burst (a first publication, several messages) loads the list once, and the note shows the newest.
const arrivalPause = 300;
const pendingArrivals = new Set<string>();
let arrivalTimer: ReturnType<typeof setTimeout> | undefined;

function onArrival(id: string) {
  pendingArrivals.add(id);
  arrivalTimer ??= setTimeout(() => void showArrival(), arrivalPause);
}

async function showArrival() {
  arrivalTimer = undefined;
  const ids = new Set(pendingArrivals);
  pendingArrivals.clear();
  const account = owner;
  const result = await getNotifications('All');
  if (!result.ok || owner !== account) return;
  const item = result.data.items.find((n) => ids.has(n.id));
  if (!item) return;
  arrived.value = item;
  arrivals.value += 1;
}

function reset() {
  unread.value = { ...empty };
  items.value = [];
  nextCursor.value = null;
  loadState.value = 'idle';
  arrived.value = null;
}

function closeAll() {
  clearTimeout(closing);
  clearTimeout(arrivalTimer);
  arrivalTimer = undefined;
  pendingArrivals.clear();
  stopPolling?.();
  stopPolling = null;
  stopLive?.();
  stopLive = null;
  forgetLive();
}

// Every signed-in shell starts it and stops it when it goes. A page change unmounts the old shell before the new one mounts, so the
// count and the stream are kept across that gap (no blink, no reconnect) and cleared only when another account starts or on sign-out.
function start(accountId: string) {
  clearTimeout(closing);
  if (owner !== accountId) {
    closeAll();
    owner = accountId;
    reset();
  }

  users += 1;
  stopPolling ??= startPolling(async () => {
    await refreshCount();
    if (!isStreamOpen()) await refreshSnapshot();
  });
  stopLive ??= openSharedLiveStream(accountId, {
    count: (counts) => {
      unread.value = counts;
    },
    notification: (row) => {
      // TASK1c: a task event changes "n tasks waiting for me"; the stream's count may come later, so ask now.
      if (isTaskKind(row.kind)) {
        void refreshCount();
      }

      void onArrival(row.id);
    },
    live: handleLiveEvent,
    reconnected: handleLiveReconnect,
    state: setStreamState,
  });
}

// The next page's shell starts it again at once, so the stream is closed only when none follows (no reconnect per page change).
function stop() {
  users = Math.max(0, users - 1);
  if (users === 0) {
    clearTimeout(closing);
    closing = setTimeout(closeAll, 2000);
  }
}

// Sign-out: the stream closes now (the server closes it too) and nothing of the account stays in memory.
export function forgetNotifications() {
  closeAll();
  owner = null;
  reset();
}

export function useNotifications() {
  return {
    unread, items, nextCursor, filter, loadState, loadingMore, arrived, arrivals, refreshCount, load, loadMore, markRead, markAll, remove, start, stop,
  };
}
