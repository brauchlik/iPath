import { computed, reactive, ref } from 'vue';
import type { ApiResult } from '@ui/api/http';
import type { CaseComment } from '@ui/api/types';
import type { Platform } from '../platform/types';
import { createImageCache, type ImageCache } from './imageCache';
import { createFollowUp } from './followUp';
import { createMinInterval } from './minInterval';
import { flushOutbox } from './outbox';
import { dayMs, policy, selfWipeDue, syncLockDue, wipeCountdown, type WipeCountdown } from './policy';
import { createScheduler, type Scheduler, type Trigger } from './scheduler';
import { openStore, type Store } from './store';
import { createSyncEngine, type SyncEngine, type SyncOutcome } from './syncEngine';
import type { SyncCall } from './syncApi';
import type { OutboxItem } from './types';
import { createVault } from './vault';

export type DataLock = 'none' | 'sync' | 'refused';
export type Phase = 'closed' | 'open' | 'unavailable';

export interface ManagerDeps {
  platform: Platform;
  call: SyncCall;
  sendComment: (item: OutboxItem) => Promise<ApiResult<CaseComment>>;
  fetchPicture: (path: string) => Promise<Blob | null>;
  // Ends the pairing together with the copy (the connection forgets the token and shows the pairing screen). Without it the self-wipe deletes the copy only.
  endPairing?: () => Promise<void>;
  now?: () => Date;
  // 0 to 1, for the random wait before a counts-reset is followed (a test passes a fixed one).
  random?: () => number;
}

const appLockKey = 'applock';
const debugLockKey = 'debuglock';
const wipePendingKey = 'wipepending';
const clockKey = 'clockHigh';
const debugWipeKey = 'debugwipe';
// Outlives the wipe on purpose: it is what the pairing screen explains. One boolean, '1' when unsent comments went with the copy.
const wipeNoticeKey = 'wipenotice';

// Everything about the phone's copy in one place: the open database, the rules that lock and wipe it, the sync, the outbox, and the few reactive
// facts the screens show (offline, how old the copy is, locked). The rules:
//  - the copy is opened only for a pairing and belongs to that device id; another device id empties it first;
//  - DataLock: after 30 days without a successful sync ("sync") or when the server refused the device ("refused") the copy is unreadable until a
//    sync confirms the device; it is stored with the copy, so a start with no network does not skip it;
//  - wipeData (device removed or expired, unpair, remove from this phone) deletes the database, its key, the image files and their key and the outbox;
//  - after 90 days without a successful sync (by the highest time seen; a clock that jumps back or a damaged date only locks) the app wipes the whole copy and the pairing by itself, warning from day 76;
//  - the optional app lock asks for the phone's own unlock at start and after a few minutes in the background (memory only, off by default).
export function createOfflineManager(deps: ManagerDeps) {
  const now = deps.now ?? (() => new Date());
  const phase = ref<Phase>('closed');
  const dataLock = ref<DataLock>('none');
  const appLockEnabled = ref(false);
  const appLocked = ref(false);
  const reachable = ref(true);
  const deviceOnline = ref(deps.platform.network.online());
  const lastSyncOn = ref<string | null>(null);
  const syncing = ref(false);
  const outboxCount = ref(0);
  const outboxItems = ref<OutboxItem[]>([]);
  const lockMinutesOverride = ref<number | null>(null);
  const wipeMinutesOverride = ref<number | null>(null);
  const countdown = ref<WipeCountdown | null>(null);
  // Set when the copy removed itself; shown on the pairing screen until the phone is paired again.
  const wipeNotice = ref<{ outbox: boolean } | null>(null);
  const revisions = reactive(new Map<string, number>());
  // Counts up when a sync the person asked for (pull to refresh) is done: the open list loads again.
  const refreshTick = ref(0);

  let store: Store | null = null;
  let images: ImageCache | null = null;
  let engine: SyncEngine | null = null;
  let scheduler: Scheduler | null = null;
  let backgroundedAt: number | null = null;
  const changeListeners = new Set<(ids: string[]) => void>();
  const forgetters = new Set<() => void>();
  // What the screens hold in memory (full case answers) goes whenever the copy stops being readable.
  const forgetMemory = () => {
    for (const forget of forgetters) forget();
    // The waiting comments in memory (texts, and whether they carry a view) go with the rest (review M3); the count stays, it is only a number.
    outboxItems.value = [];
  };

  const online = computed(() => reachable.value && deviceOnline.value);
  const hasCopy = computed(() => phase.value === 'open' && lastSyncOn.value !== null);
  const readable = computed(() => phase.value === 'open' && dataLock.value === 'none' && !appLocked.value);
  const locked = computed(() => dataLock.value !== 'none' || appLocked.value);
  // The setting of a test build can only shorten the 30 days.
  const lockMs = () => (__DEBUG_TOOLS__ && lockMinutesOverride.value !== null ? Math.min(lockMinutesOverride.value, policy.maxLockMinutes) * 60_000 : policy.lockDays * dayMs);
  const wipeMs = () => (__DEBUG_TOOLS__ && wipeMinutesOverride.value !== null ? Math.min(wipeMinutesOverride.value, policy.maxSelfWipeMinutes) * 60_000 : policy.selfWipeDays * dayMs);
  // The warning window is the same share of the period in a test build as the 14 days are of the 90.
  const warnMs = () => (wipeMs() * policy.selfWipeWarnDays) / policy.selfWipeDays;
  // The highest time the app has seen (kept with the copy): a clock set back gains nothing once the app has run.
  let highest = 0;
  const clockNow = (): Date => {
    const t = now().getTime();
    if (t > highest) highest = t;
    return new Date(Math.max(t, highest));
  };
  const curtain = ref(false);
  // A wipe that could not delete everything: shown on the screen and tried again at the next start.
  const wipeFailed = ref(false);

  deps.platform.network.onChange((up) => {
    deviceOnline.value = up;
    if (up) {
      reachable.value = true;
      void requestSync('network');
    }
  });

  const needStore = () => {
    if (!store) throw new Error('the offline copy is not open');
    return store;
  };

  function notify(ids: string[]) {
    if (ids.length === 0) return;
    for (const id of ids) revisions.set(id, (revisions.get(id) ?? 0) + 1);
    for (const listener of changeListeners) listener(ids);
  }

  async function refreshOutboxCount() {
    // Without the pictures of saved views (the list in memory is for counting and for the settings screen; the case's own list reads them, `outboxFor`).
    const list = store ? await store.outbox(undefined, false) : [];
    outboxItems.value = readable.value ? list : [];
    outboxCount.value = list.length;
  }

  async function setLock(next: DataLock) {
    dataLock.value = next;
    if (next !== 'none') forgetMemory();
    if (store) await store.setMeta('lock', next === 'none' ? null : next);
    if (next === 'none') await refreshOutboxCount();
  }

  // Re-evaluated at start, when the app comes to the front and every minute while it is open.
  async function evaluateLock(): Promise<void> {
    if (!store) return;
    const current = clockNow();
    // A future last sync is judged by the raw clock, everything else by the highest time seen.
    // A sync in flight may still confirm the device; its end evaluates again.
    if (!syncing.value && selfWipeDue(current, lastSyncOn.value, wipeMs())) {
      await selfWipe();
      return;
    }

    countdown.value = wipeCountdown(current, lastSyncOn.value, wipeMs(), warnMs());
    if (dataLock.value === 'none' && (syncLockDue(current, lastSyncOn.value, lockMs()) || syncLockDue(now(), lastSyncOn.value, lockMs()))) await setLock('sync');
    await store.setMeta(clockKey, new Date(highest).toISOString());
  }

  async function runFull(): Promise<SyncOutcome> {
    if (!store || !engine) return { ok: false, reason: 'error', status: 0, code: 'Offline.NotOpen' };
    syncing.value = true;
    try {
      const flushed = await flushOutbox(store, deps.sendComment);
      await refreshOutboxCount();
      const outcome = await engine.run();
      // What the database says, ok or not: a sync can fail after its last page was stored, and memory and disk must agree.
      lastSyncOn.value = await store.getMeta<string>('lastSyncOn');
      if (outcome.ok) {
        reachable.value = true;
        if (dataLock.value !== 'none') await setLock('none');
        // A confirming sync is the anchor: it also resets the guard, so a clock that was once far ahead cannot wipe or lock a copy the server just confirmed.
        highest = now().getTime();
        await evaluateLock();
        notify([...outcome.changed, ...outcome.removed, ...flushed.touched]);
        if (scheduler?.lastTrigger === 'refresh') refreshTick.value++;
        await images?.sweep();
      } else if (outcome.reason === 'network') {
        reachable.value = false;
      } else if (outcome.reason !== 'unauthorized') {
        reachable.value = true;
      }

      return outcome;
    } finally {
      syncing.value = false;
    }
  }

  // A sync that did not confirm the device leaves the self-wipe due when its time came during the sync.
  async function runAndCheck(): Promise<SyncOutcome> {
    const outcome = await runFull();
    if (!outcome.ok) await evaluateLock();
    return outcome;
  }

  function build(opened: Store) {
    images = createImageCache({ store: opened, files: deps.platform.files, vault: createVault(deps.platform.secureStorage), now, fetchPicture: deps.fetchPicture });
    engine = createSyncEngine({
      store: opened,
      call: deps.call,
      now,
      forget: (names) => images?.forget(names) ?? Promise.resolve(),
      stored: (cases) => void images?.prefetchPreviews(cases),
    });
    scheduler = createScheduler({ run: runAndCheck, now: () => now().getTime() });
  }

  // Opens the copy for this pairing. A database that cannot be opened (its key is gone, a newer app wrote it) leaves the app online-only.
  async function bind(deviceId: string): Promise<void> {
    if (phase.value === 'open') return;
    try {
      const db = await deps.platform.database.open();
      const opened = await openStore(db);
      if ((await opened.getMeta<string>('deviceId')) !== deviceId) {
        await opened.clearAll();
        await deps.platform.files.removeAll();
        await createVault(deps.platform.secureStorage).forgetKey();
        await opened.setMeta('deviceId', deviceId);
      }

      store = opened;
      build(opened);
      lastSyncOn.value = await opened.getMeta<string>('lastSyncOn');
      dataLock.value = (await opened.getMeta<DataLock>('lock')) ?? 'none';
      phase.value = 'open';
    } catch {
      store = null;
      phase.value = 'unavailable';
    }

    appLockEnabled.value = (await deps.platform.secureStorage.get(appLockKey).catch(() => null)) === '1';
    appLocked.value = appLockEnabled.value;
    const override = __DEBUG_TOOLS__ ? Number(await deps.platform.secureStorage.get(debugLockKey).catch(() => null)) : 0;
    lockMinutesOverride.value = override > 0 ? Math.min(override, policy.maxLockMinutes) : null;
    const wipeOverride = __DEBUG_TOOLS__ ? Number(await deps.platform.secureStorage.get(debugWipeKey).catch(() => null)) : 0;
    wipeMinutesOverride.value = wipeOverride > 0 ? Math.min(wipeOverride, policy.maxSelfWipeMinutes) : null;
    // A pairing that opens the copy ends what the pairing screen said about the last wipe.
    await deps.platform.secureStorage.remove(wipeNoticeKey).catch(() => undefined);
    wipeNotice.value = null;
    highest = Date.parse((await store?.getMeta<string>(clockKey)) ?? '') || 0;
    await refreshOutboxCount();
    await evaluateLock();
    await images?.sweep().catch(() => undefined);
  }

  async function requestSync(trigger: Trigger): Promise<SyncOutcome | null> {
    if (phase.value !== 'open' || !scheduler) return null;
    return scheduler.request(trigger);
  }

  // LIVE2: "counts-reset" (the one content-free event for a membership change, also raised by mark-read): the group list in the copy is taken from the server again
  // and a sync follows only if the list changed (the new group's cases, or the cases of a group the person left going), after a short wait that merges a burst of events into one run.
  // The same rule as onLiveEvent: only an open copy that is not locked.
  const followable = () => phase.value === 'open' && dataLock.value === 'none';
  let refreshGroups: (() => Promise<boolean>) | null = null;
  // The syncs it starts keep a minimum interval (a "mark read" raises the same event), with one more at the end of the interval if events came meanwhile.
  const membershipSyncs = createMinInterval({
    minMs: policy.membershipSyncMinMs,
    run: () => {
      if (followable()) void requestSync('live');
    },
  });
  const membership = createFollowUp({
    delayMs: () => policy.membershipFollowMs + Math.floor((deps.random ?? Math.random)() * policy.membershipJitterMs),
    run: async () => {
      if (!followable()) return;
      // The refresh says whether the stored list changed; a "mark read" or a repeated event leaves it as it was, and then nothing syncs.
      const changed = await (refreshGroups?.() ?? Promise.resolve(false)).catch(() => false);
      if (changed && followable()) membershipSyncs.request();
    },
  });

  // One wipe at a time: a second call (pair again right after a removal) waits for the first, so the plugin never sees two deletions at once.
  let wiping: Promise<void> | null = null;
  const wipeData = (): Promise<void> => (wiping ??= doWipe().finally(() => (wiping = null)));

  // Every step is tried whatever the others did; the wipe is complete only when all of them worked. A marker in secure storage says a wipe is under way, so one that
  // was cut short (the process died) or failed is finished at the next start, and a failure is shown, not swallowed.
  async function doWipe(): Promise<void> {
    scheduler?.stop();
    membership.cancel();
    membershipSyncs.cancel();
    const storage = deps.platform.secureStorage;
    let complete = true;
    const step = async (action: () => Promise<unknown>) => {
      try {
        await action();
      } catch {
        complete = false;
      }
    };

    await step(() => storage.set(wipePendingKey, '1'));
    try {
      await store?.clearAll();
      await store?.close();
    } catch {
      // The file is deleted below either way.
    }

    await step(() => deps.platform.files.removeAll());
    await step(() => createVault(storage).forgetKey());
    await step(() => deps.platform.database.destroy());
    await step(() => storage.remove(appLockKey));
    await step(() => storage.remove(debugLockKey));
    await step(() => storage.remove(debugWipeKey));
    if (complete) await step(() => storage.remove(wipePendingKey));
    wipeFailed.value = !complete;
    forgetMemory();
    store = null;
    images = null;
    engine = null;
    scheduler = null;
    phase.value = 'closed';
    dataLock.value = 'none';
    appLockEnabled.value = false;
    appLocked.value = false;
    lastSyncOn.value = null;
    countdown.value = null;
    outboxCount.value = 0;
    revisions.clear();
  }

  // The copy removes itself: whether unsent comments go with it is recorded first (and survives the wipe), then the pairing and the copy end together
  // through the one serialised wipe. A second call while one runs waits for it.
  let selfWiping: Promise<void> | null = null;
  const selfWipe = (): Promise<void> => (selfWiping ??= doSelfWipe().finally(() => (selfWiping = null)));

  async function doSelfWipe(): Promise<void> {
    // Before any await: a foreground sync that follows a resume must not start on the database that is about to close.
    scheduler?.stop();
    membership.cancel();
    membershipSyncs.cancel();
    const outbox = (await store?.outbox(undefined, false).catch(() => null))?.length ? true : outboxCount.value > 0;
    wipeNotice.value = { outbox };
    await deps.platform.secureStorage.set(wipeNoticeKey, outbox ? '1' : '0').catch(() => undefined);
    try {
      await deps.endPairing?.();
    } catch {
      // Ending the pairing failed (secure storage): the copy goes all the same, the pairing ends at the next start.
    } finally {
      await wipeData();
    }
  }

  return {
    phase, dataLock, appLocked, curtain, wipeFailed, appLockEnabled, reachable, online, deviceOnline, lastSyncOn, syncing, outboxCount, readable, locked, hasCopy, lockMinutesOverride, wipeMinutesOverride, wipeNotice,
    revisions,
    refreshTick,
    // The countdown to the self-wipe once the copy has a last sync; `warn` is true from 14 days (a test build: the same share) before.
    countdown,
    outboxItems,
    get store() {
      return needStore();
    },
    get images() {
      return images;
    },
    get engine() {
      return engine;
    },
    bind,
    wipeData,
    evaluateLock,
    requestSync,
    notify,
    markReachable: (value: boolean) => {
      reachable.value = value;
    },
    onForget(listener: () => void) {
      forgetters.add(listener);
      return () => forgetters.delete(listener);
    },
    onChange(listener: (ids: string[]) => void) {
      changeListeners.add(listener);
      return () => changeListeners.delete(listener);
    },
    async lockRefused() {
      if (phase.value === 'open') await setLock('refused');
    },

    // The data layer says how the stored group list is refreshed (it fetches the groups and writes them into the copy).
    setGroupRefresher(refresh: () => Promise<boolean>) {
      refreshGroups = refresh;
    },

    // "counts-reset": true when the copy takes it over (the caller then leaves the in-memory refetch to it), false when it cannot (not open, locked).
    onCountsReset(): boolean {
      if (!followable() || !refreshGroups) return false;
      membership.trigger();
      return true;
    },

    // A live event. A new case holds only its author's text: fetch exactly that case. A comment is another member's text next to others' (a compressed
    // `ids` answer would be one a member can trigger, ADR 0003): if the case is held, an ordinary incremental sync brings it; if not, nothing (the scope's sync does).
    async onLiveEvent(kind: 'case-posted' | 'comment-posted', id: string): Promise<void> {
      if (phase.value !== 'open' || dataLock.value !== 'none') return;
      if (kind === 'case-posted') return this.syncCase(id);
      if (await needStore().getCase(id)) await requestSync('live');
    },

    // The files of removed cases go with them.
    async dropCases(ids: string[]): Promise<void> {
      const s = needStore();
      const files = await s.imagesOfCases(ids);
      await s.removeCases(ids);
      await images?.forget(files.map((f) => f.file));
    },

    // The every-minute tick: the lock rule, and stale pictures (also while offline).
    async tick(): Promise<void> {
      await evaluateLock();
      await images?.sweep().catch(() => undefined);
    },

    async syncCase(id: string): Promise<void> {
      if (phase.value !== 'open' || !engine || dataLock.value !== 'none') return;
      if (scheduler && now().getTime() < scheduler.blockedUntil) return;
      const outcome = await engine.fetchCases([id]);
      if (outcome.ok) notify([...outcome.changed, ...outcome.removed]);
      else if (outcome.reason === 'network') reachable.value = false;
      else if (outcome.reason === 'rateLimited') scheduler?.block(outcome.retryAfterMs);
    },

    // The comment goes into the outbox first; the caller then tries to send it (data layer) or leaves it for the next sync.
    async enqueue(item: Omit<OutboxItem, 'status' | 'error' | 'attempts'>): Promise<void> {
      await needStore().addOutbox(item);
      await refreshOutboxCount();
    },
    async outboxFor(caseId: string): Promise<OutboxItem[]> {
      return phase.value === 'open' ? needStore().outbox(caseId) : [];
    },
    async settleOutbox(id: string, outcome: 'sent' | 'waiting' | { failed: string }): Promise<void> {
      const s = needStore();
      if (outcome === 'sent') await s.removeOutbox(id);
      else if (outcome === 'waiting') await s.setOutboxState(id, 'waiting', null, false);
      else await s.setOutboxState(id, 'failed', outcome.failed, true);
      await refreshOutboxCount();
    },
    async discardOutbox(id: string): Promise<void> {
      await needStore().removeOutbox(id);
      await refreshOutboxCount();
    },
    refreshOutboxCount,

    async setAppLock(enabled: boolean): Promise<boolean> {
      if (enabled) {
        if (!(await deps.platform.deviceUnlock.available())) return false;
        if (!(await deps.platform.deviceUnlock.authenticate('iPath'))) return false;
        await deps.platform.secureStorage.set(appLockKey, '1');
      } else {
        await deps.platform.secureStorage.remove(appLockKey);
      }

      appLockEnabled.value = enabled;
      appLocked.value = false;
      return true;
    },
    async unlockApp(reason: string): Promise<boolean> {
      if (!(await deps.platform.deviceUnlock.authenticate(reason))) return false;
      appLocked.value = false;
      void refreshOutboxCount().catch(() => undefined);
      return true;
    },
    // Back in front after at least the set time in the background: ask again.
    // Going to the background with the app lock on puts a blank curtain up at once, so the last screen is never painted again on return; coming back
    // asks for the unlock (or just drops the curtain) by the time away. A clock set back (negative time away) counts as "lock now".
    onActive(active: boolean) {
      if (!active) {
        backgroundedAt = now().getTime();
        clockNow();
        if (appLockEnabled.value) curtain.value = true;
        return;
      }

      const away = backgroundedAt === null ? 0 : now().getTime() - backgroundedAt;
      if (appLockEnabled.value && backgroundedAt !== null && (away < 0 || away >= policy.appLockAfterMs)) {
        appLocked.value = true;
        forgetMemory();
      }

      curtain.value = false;
      backgroundedAt = null;
      void evaluateLock();
    },
    // A wipe cut short or failed earlier is finished (also when no pairing is stored).
    async finishPendingWipe(): Promise<void> {
      const notice = await deps.platform.secureStorage.get(wipeNoticeKey).catch(() => null);
      if (notice !== null && !wipeNotice.value) wipeNotice.value = { outbox: notice === '1' };
      if ((await deps.platform.secureStorage.get(wipePendingKey).catch(() => null)) === '1') await wipeData();
    },
    async setDebugWipeMinutes(minutes: number | null): Promise<void> {
      if (!__DEBUG_TOOLS__) return;
      wipeMinutesOverride.value = minutes && minutes > 0 ? Math.min(minutes, policy.maxSelfWipeMinutes) : null;
      if (minutes && minutes > 0) await deps.platform.secureStorage.set(debugWipeKey, String(Math.min(minutes, policy.maxSelfWipeMinutes)));
      else await deps.platform.secureStorage.remove(debugWipeKey);
      await evaluateLock();
    },
    async setDebugLockMinutes(minutes: number | null): Promise<void> {
      if (!__DEBUG_TOOLS__) return;
      lockMinutesOverride.value = minutes && minutes > 0 ? Math.min(minutes, policy.maxLockMinutes) : null;
      if (minutes && minutes > 0) await deps.platform.secureStorage.set(debugLockKey, String(Math.min(minutes, policy.maxLockMinutes)));
      else await deps.platform.secureStorage.remove(debugLockKey);
      await evaluateLock();
    },
  };
}

export type OfflineManager = ReturnType<typeof createOfflineManager>;
