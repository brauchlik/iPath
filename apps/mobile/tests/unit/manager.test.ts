import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { ApiResult } from '@ui/api/http';
import type { CaseComment } from '@ui/api/types';
import { createOfflineManager, type OfflineManager } from '../../src/offline/manager';
import { describeWipe } from '../../src/offline/freshness';
import { dayMs, policy } from '../../src/offline/policy';
import type { OutboxItem } from '../../src/offline/types';
import type { Platform } from '../../src/platform/types';
import { comment, syncCase } from '../helpers/fixtures';
import { testPlatform } from '../helpers/platform';
import { createSyncServer } from '../helpers/syncServer';

let platform: Platform;
let server: ReturnType<typeof createSyncServer>;
let clock: Date;
let sent: OutboxItem[];
let sendAnswer: () => ApiResult<CaseComment>;
const unlockAnswers: boolean[] = [];

const created = (): CaseComment => comment('sent', 'text', clock.toISOString());
let random = 0;
function make(): OfflineManager {
  return createOfflineManager({
    platform,
    random: () => random,
    call: server.call,
    sendComment: (item) => {
      sent.push(item);
      return Promise.resolve(sendAnswer());
    },
    fetchPicture: () => Promise.resolve(null),
    now: () => clock,
  });
}

beforeEach(() => {
  server = createSyncServer();
  clock = new Date('2026-11-22T10:00:00Z');
  random = 0;
  sent = [];
  sendAnswer = () => ({ ok: true, status: 201, data: created() });
  unlockAnswers.length = 0;
  platform = testPlatform({
    deviceUnlock: { available: () => Promise.resolve(true), authenticate: () => Promise.resolve(unlockAnswers.shift() ?? true) },
  });
});

describe('opening the copy', () => {
  it('bind_firstTime_opensAnEmptyCopyForThisDevice', async () => {
    const manager = make();
    await manager.bind('device-1');
    expect(manager.phase.value).toBe('open');
    expect(manager.hasCopy.value).toBe(false);
    expect(manager.readable.value).toBe(true);
  });

  it('bind_anotherDevice_emptiesTheCopyFirst', async () => {
    server.set(syncCase('a'));
    const first = make();
    await first.bind('device-1');
    await first.requestSync('open');
    expect(await first.store.caseIds()).toEqual(['a']);
    await first.store.close();

    const second = make();
    await second.bind('device-2');
    expect(await second.store.caseIds()).toEqual([]);
    expect(second.lastSyncOn.value).toBeNull();
  });

  it('bind_databaseCannotBeOpened_theAppWorksOnlineOnly', async () => {
    const host = platform.database as unknown as { failNextOpen: () => void };
    host.failNextOpen();
    const manager = make();
    await manager.bind('device-1');
    expect(manager.phase.value).toBe('unavailable');
    expect(manager.readable.value).toBe(false);
    expect(await manager.requestSync('open')).toBeNull();
  });
});

describe('the 30-day lock', () => {
  async function synced() {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    return manager;
  }

  it('evaluateLock_29Days_stillReadable', async () => {
    const manager = await synced();
    clock = new Date(clock.getTime() + 29 * dayMs);
    await manager.evaluateLock();
    expect(manager.readable.value).toBe(true);
  });

  it('evaluateLock_31Days_locksUntilASyncConfirms', async () => {
    const manager = await synced();
    clock = new Date(clock.getTime() + 31 * dayMs);
    await manager.evaluateLock();
    expect(manager.dataLock.value).toBe('sync');
    expect(manager.readable.value).toBe(false);
    const outcome = await manager.requestSync('refresh');
    expect(outcome?.ok).toBe(true);
    expect(manager.dataLock.value).toBe('none');
    expect(manager.readable.value).toBe(true);
  });

  it('evaluateLock_syncFailsOffline_staysLocked', async () => {
    const manager = await synced();
    clock = new Date(clock.getTime() + 31 * dayMs);
    await manager.evaluateLock();
    server.failures.push('network');
    await manager.requestSync('refresh');
    expect(manager.readable.value).toBe(false);
  });

  it('evaluateLock_lockSurvivesARestart', async () => {
    const manager = await synced();
    clock = new Date(clock.getTime() + 31 * dayMs);
    await manager.evaluateLock();
    await manager.store.close();
    const restarted = make();
    await restarted.bind('device-1');
    expect(restarted.dataLock.value).toBe('sync');
    expect(restarted.readable.value).toBe(false);
  });

  it('evaluateLock_onceLocked_aClockSetBackDoesNotUnlock', async () => {
    const manager = await synced();
    clock = new Date(clock.getTime() + 31 * dayMs);
    await manager.evaluateLock();
    clock = new Date(clock.getTime() - 40 * dayMs);
    await manager.evaluateLock();
    expect(manager.dataLock.value).toBe('sync');
    expect(manager.readable.value).toBe(false);
  });

  it('setDebugLockMinutes_shortensTheLock', async () => {
    const manager = await synced();
    await manager.setDebugLockMinutes(5);
    clock = new Date(clock.getTime() + 4 * 60_000);
    await manager.evaluateLock();
    expect(manager.readable.value).toBe(true);
    clock = new Date(clock.getTime() + 2 * 60_000);
    await manager.evaluateLock();
    expect(manager.dataLock.value).toBe('sync');
    await manager.setDebugLockMinutes(null);
    expect(manager.lockMinutesOverride.value).toBeNull();
  });

  it('lockRefused_makesTheCopyUnreadableUntilASyncConfirmsAndSurvivesARestart', async () => {
    const manager = await synced();
    await manager.lockRefused();
    expect(manager.readable.value).toBe(false);
    await manager.store.close();
    const restarted = make();
    await restarted.bind('device-1');
    expect(restarted.dataLock.value).toBe('refused');
    expect((await restarted.requestSync('open'))?.ok).toBe(true);
    expect(restarted.readable.value).toBe(true);
  });

  it('lock_clearsWhatTheScreensHoldInMemory', async () => {
    const manager = await synced();
    const forget = vi.fn();
    manager.onForget(forget);
    await manager.lockRefused();
    expect(forget).toHaveBeenCalled();
  });
});

describe('wipe', () => {
  it('wipeData_removesTheDatabaseTheFilesTheOutboxAndTheKeys', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    await manager.enqueue({ id: 'g1', caseId: 'a', text: 'waiting', documentId: null, commentType: null, createdOn: clock.toISOString() });
    await platform.secureStorage.set('imagekey', 'k');
    await manager.setAppLock(true);
    await manager.wipeData();
    expect(manager.phase.value).toBe('closed');
    expect(manager.hasCopy.value).toBe(false);
    expect((platform.database as unknown as { exists: () => boolean }).exists()).toBe(false);
    expect((platform.files as unknown as { names: () => string[] }).names()).toEqual([]);
    expect(await platform.secureStorage.get('imagekey')).toBeNull();
    expect(await platform.secureStorage.get('applock')).toBeNull();
    const again = make();
    await again.bind('device-1');
    expect(await again.store.caseIds()).toEqual([]);
    expect(await again.store.outbox()).toEqual([]);
  });
});

describe('the optional app lock', () => {
  it('setAppLock_needsThePhonesOwnUnlock', async () => {
    const manager = make();
    await manager.bind('device-1');
    unlockAnswers.push(false);
    expect(await manager.setAppLock(true)).toBe(false);
    expect(manager.appLockEnabled.value).toBe(false);
    expect(await manager.setAppLock(true)).toBe(true);
    expect(manager.appLockEnabled.value).toBe(true);
  });

  it('setAppLock_phoneHasNoScreenLock_isRefused', async () => {
    platform = testPlatform({ deviceUnlock: { available: () => Promise.resolve(false), authenticate: () => Promise.resolve(true) } });
    const manager = make();
    await manager.bind('device-1');
    expect(await manager.setAppLock(true)).toBe(false);
  });

  it('bind_withTheLockOn_startsLockedAndUnlocksWithThePhone', async () => {
    const first = make();
    await first.bind('device-1');
    await first.setAppLock(true);
    const restarted = make();
    await restarted.bind('device-1');
    expect(restarted.appLocked.value).toBe(true);
    expect(restarted.readable.value).toBe(false);
    unlockAnswers.push(false);
    expect(await restarted.unlockApp('x')).toBe(false);
    expect(restarted.appLocked.value).toBe(true);
    expect(await restarted.unlockApp('x')).toBe(true);
    expect(restarted.readable.value).toBe(true);
  });

  it('onActive_backAfterFourMinutes_locksAgain_afterOneMinute_doesNot', async () => {
    const manager = make();
    await manager.bind('device-1');
    await manager.setAppLock(true);
    manager.onActive(false);
    clock = new Date(clock.getTime() + 60_000);
    manager.onActive(true);
    expect(manager.appLocked.value).toBe(false);
    manager.onActive(false);
    clock = new Date(clock.getTime() + 4 * 60_000);
    manager.onActive(true);
    expect(manager.appLocked.value).toBe(true);
  });

  // Review M3: the waiting list in memory holds pictures; it goes with the app lock, the data lock and the wipe like every other in-memory copy of the data.
  const view = { x: 0.1, y: 0.2, width: 0.3, height: 0.25, thumbnail: '/9j/QUJD' };
  async function withWaitingView() {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.enqueue({ id: 'g1', caseId: 'a', text: 'with a picture', documentId: 'slide', commentType: null, viewRegion: view, createdOn: clock.toISOString() });
    expect(manager.outboxItems.value).toHaveLength(1);
    return manager;
  }

  it('theWaitingListInMemory_isClearedByTheAppLock_andFilledAgainByTheUnlock', async () => {
    const manager = await withWaitingView();
    await manager.setAppLock(true);
    manager.onActive(false);
    clock = new Date(clock.getTime() + 4 * 60_000);
    manager.onActive(true);
    expect(manager.appLocked.value).toBe(true);

    expect(manager.outboxItems.value).toEqual([]);

    expect(await manager.unlockApp('iPath')).toBe(true);
    await vi.waitFor(() => expect(manager.outboxItems.value).toHaveLength(1));
  });

  it('theWaitingListInMemory_isClearedByTheDataLock', async () => {
    const manager = await withWaitingView();
    await manager.lockRefused();
    expect(manager.outboxItems.value).toEqual([]);
  });

  it('theWaitingListInMemory_isClearedByAWipe', async () => {
    const manager = await withWaitingView();
    await manager.wipeData();
    expect(manager.outboxItems.value).toEqual([]);
  });

  // Review M4: the list the settings screen reads does not carry the pictures across the bridge; the case's own list does.
  it('theWaitingListInMemory_hasNoPictures_butSaysWhichRowsHaveAView_theCasesListHasThePicture', async () => {
    const manager = await withWaitingView();
    expect(manager.outboxItems.value[0]).toMatchObject({ id: 'g1', text: 'with a picture', hasView: true });
    expect(manager.outboxItems.value[0]!.viewRegion).toBeUndefined();
    expect((await manager.outboxFor('a'))[0]!.viewRegion).toEqual(view);
    expect(manager.outboxCount.value).toBe(1);
  });

  it('onActive_lockOff_neverLocks', async () => {
    const manager = make();
    await manager.bind('device-1');
    manager.onActive(false);
    clock = new Date(clock.getTime() + 60 * 60_000);
    manager.onActive(true);
    expect(manager.appLocked.value).toBe(false);
  });
});

describe('the outbox in a sync', () => {
  it('requestSync_sendsTheOutboxBeforeSyncingAndTellsTheCase', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.enqueue({ id: 'g1', caseId: 'a', text: 'written offline', documentId: null, commentType: null, createdOn: clock.toISOString() });
    const changed: string[][] = [];
    manager.onChange((ids) => changed.push(ids));
    await manager.requestSync('network');
    expect(sent.map((i) => i.id)).toEqual(['g1']);
    expect(await manager.store.outbox()).toEqual([]);
    expect(manager.outboxCount.value).toBe(0);
    expect(changed.flat()).toContain('a');
  });

  it('requestSync_aCommentWaitingWithAView_isSentWithItsRegionAndPicture', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    const view = { x: 0.1, y: 0.2, width: 0.3, height: 0.25, thumbnail: '/9j/QUJD' };
    await manager.enqueue({ id: 'g1', caseId: 'a', text: 'in this area', documentId: 'slide', commentType: null, viewRegion: view, createdOn: clock.toISOString() });
    await manager.enqueue({ id: 'g2', caseId: 'a', text: 'plain', documentId: null, commentType: null, createdOn: clock.toISOString() });
    await manager.requestSync('network');
    expect(sent.map((i) => [i.id, i.viewRegion ?? null])).toEqual([['g1', view], ['g2', null]]);
  });

  it('requestSync_noAnswerFromTheServer_keepsTheCommentWaitingWithItsId', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.enqueue({ id: 'g1', caseId: 'a', text: 'x', documentId: null, commentType: null, createdOn: clock.toISOString() });
    sendAnswer = () => ({ ok: false, status: 0, code: null, errors: {} });
    await manager.requestSync('network');
    await manager.requestSync('network');
    expect(sent.map((i) => i.id)).toEqual(['g1', 'g1']);
    expect(manager.outboxCount.value).toBe(1);
  });

  it('syncCase_whileLocked_doesNothing', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.lockRefused();
    const before = server.calls.length;
    await manager.syncCase('a');
    expect(server.calls.length).toBe(before);
  });
});

describe('reachability', () => {
  it('requestSync_networkFailure_marksTheAppOffline_andTheNextSuccessOnline', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    server.failures.push('network');
    await manager.requestSync('open');
    expect(manager.online.value).toBe(false);
    await manager.requestSync('refresh');
    expect(manager.online.value).toBe(true);
  });
});

describe('back-off and serialised wipes', () => {
  it('syncCase_after429_waitsAndSendsNothingMore', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    server.retryAfter(120);
    server.failures.push('rate');
    await manager.syncCase('a');
    const calls = server.calls.length;
    await manager.syncCase('a');
    await manager.syncCase('a');
    expect(server.calls.length).toBe(calls);
    clock = new Date(clock.getTime() + 121_000);
    await manager.syncCase('a');
    expect(server.calls.length).toBe(calls + 1);
  });

  it('wipeData_calledTwiceAtOnce_runsOnce_theSecondWaitsForTheFirst', async () => {
    const manager = make();
    await manager.bind('device-1');
    const destroy = vi.spyOn(platform.database, 'destroy');
    await Promise.all([manager.wipeData(), manager.wipeData()]);
    expect(destroy).toHaveBeenCalledTimes(1);
    await manager.wipeData();
    expect(destroy).toHaveBeenCalledTimes(2);
  });
});

describe('live events (ADR 0003: no compressed fetch a member can trigger)', () => {
  async function opened() {
    server.set(syncCase('held'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    server.calls.length = 0;
    return manager;
  }

  it('onLiveEvent_commentOnAHeldCase_isAnOrdinarySyncNotAFetchByIds', async () => {
    const manager = await opened();
    await manager.onLiveEvent('comment-posted', 'held');
    expect(server.calls).toHaveLength(1);
    expect(server.calls[0]?.ids).toBeUndefined();
    expect(server.calls[0]?.position).toBeDefined();
  });

  it('onLiveEvent_commentOnACaseNotHeld_doesNothing', async () => {
    const manager = await opened();
    await manager.onLiveEvent('comment-posted', 'old-case-of-a-group');
    expect(server.calls).toHaveLength(0);
  });

  it('onLiveEvent_newCase_fetchesThatCaseByIds', async () => {
    const manager = await opened();
    server.set(syncCase('fresh'));
    await manager.onLiveEvent('case-posted', 'fresh');
    expect(server.calls).toHaveLength(1);
    expect(server.calls[0]?.ids).toEqual(['fresh']);
  });
});

describe('membership changes (LIVE2: counts-reset)', () => {
  const wait = (ms: number) => new Promise((r) => setTimeout(r, ms));
  async function opened() {
    server.set(syncCase('held'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    server.calls.length = 0;
    return manager;
  }

  it('onCountsReset_aBurst_refreshesTheGroupsOnceAndSyncsOnce', async () => {
    vi.useFakeTimers();
    try {
      const manager = await opened();
      const refresh = vi.fn().mockResolvedValue(true);
      manager.setGroupRefresher(refresh);
      for (let i = 0; i < 12; i++) expect(manager.onCountsReset()).toBe(true);
      expect(refresh).not.toHaveBeenCalled();
      expect(server.calls).toHaveLength(0);
      await vi.advanceTimersByTimeAsync(policy.membershipFollowMs + 50);
      expect(refresh).toHaveBeenCalledTimes(1);
      expect(server.calls).toHaveLength(1);
      expect(server.calls[0]?.position).toBeDefined();
      expect(server.calls[0]?.ids).toBeUndefined();
    } finally {
      vi.useRealTimers();
    }
  });

  // mark-read style events: the stored list is refreshed each time (here: always reported as changed, the worst case), but syncs keep a minimum interval
  it('onCountsReset_aBurstOverFiveMinutes_syncsAtMostOncePerMinimumInterval_andTheLastEventIsNotLost', async () => {
    vi.useFakeTimers();
    try {
      const manager = await opened();
      manager.setGroupRefresher(vi.fn().mockResolvedValue(true));
      const at: number[] = [];
      let seen = 0;
      for (let second = 0; second < 300; second++) {
        if (second % 10 === 0) manager.onCountsReset();
        await vi.advanceTimersByTimeAsync(1000);
        while (seen < server.calls.length) {
          at.push(second);
          seen++;
        }
      }

      expect(at.length).toBeGreaterThanOrEqual(4);
      expect(at.length).toBeLessThanOrEqual(5);
      for (let i = 1; i < at.length; i++) expect(at[i]! - at[i - 1]!).toBeGreaterThanOrEqual(policy.membershipSyncMinMs / 1000 - 1);
      // The last event came at 290 s: its sync is still to come (one trailing sync), then nothing more.
      const before = server.calls.length;
      await vi.advanceTimersByTimeAsync(policy.membershipSyncMinMs + 5000);
      expect(server.calls.length).toBe(before + 1);
      await vi.advanceTimersByTimeAsync(5 * policy.membershipSyncMinMs);
      expect(server.calls.length).toBe(before + 1);
    } finally {
      vi.useRealTimers();
    }
  });

  it('onCountsReset_afterAnIdlePeriod_theFirstEventSyncsAfterTheDebounce', async () => {
    vi.useFakeTimers();
    try {
      const manager = await opened();
      manager.setGroupRefresher(vi.fn().mockResolvedValue(true));
      manager.onCountsReset();
      await vi.advanceTimersByTimeAsync(policy.membershipFollowMs + 50);
      expect(server.calls).toHaveLength(1);
      await vi.advanceTimersByTimeAsync(10 * policy.membershipSyncMinMs);
      manager.onCountsReset();
      await vi.advanceTimersByTimeAsync(policy.membershipFollowMs + 50);
      expect(server.calls).toHaveLength(2);
    } finally {
      vi.useRealTimers();
    }
  });

  it('onCountsReset_theListIsUnchanged_noSyncGoesOut_evenAfterManyEvents', async () => {
    vi.useFakeTimers();
    try {
      const manager = await opened();
      const refresh = vi.fn().mockResolvedValue(false);
      manager.setGroupRefresher(refresh);
      for (let i = 0; i < 8; i++) {
        manager.onCountsReset();
        await vi.advanceTimersByTimeAsync(policy.membershipFollowMs + 50);
      }

      expect(refresh).toHaveBeenCalledTimes(8);
      expect(server.calls).toHaveLength(0);
    } finally {
      vi.useRealTimers();
    }
  });

  // many phones get the same event at the same moment: each waits a random 0 to 3 s on top of the debounce
  it('onCountsReset_theRandomDelay_isAddedToTheDebounce_between0And3Seconds', async () => {
    vi.useFakeTimers();
    try {
      for (const [roll, extra] of [[0, 0], [0.5, 1500], [0.999, 2997]] as const) {
        random = roll;
        server.calls.length = 0;
        const manager = await opened();
        manager.setGroupRefresher(vi.fn().mockResolvedValue(true));
        manager.onCountsReset();
        await vi.advanceTimersByTimeAsync(policy.membershipFollowMs + extra - 100);
        expect(server.calls, `roll ${roll}: too early`).toHaveLength(0);
        await vi.advanceTimersByTimeAsync(200);
        expect(server.calls, `roll ${roll}: not synced`).toHaveLength(1);
        await manager.wipeData();
      }
    } finally {
      vi.useRealTimers();
    }
  });

  it('onCountsReset_theListChanged_syncsAfterTheDebounce_butNotBefore', async () => {
    vi.useFakeTimers();
    try {
      const manager = await opened();
      manager.setGroupRefresher(vi.fn().mockResolvedValue(true));
      manager.onCountsReset();
      await vi.advanceTimersByTimeAsync(policy.membershipFollowMs - 100);
      expect(server.calls).toHaveLength(0);
      await vi.advanceTimersByTimeAsync(200);
      expect(server.calls).toHaveLength(1);
    } finally {
      vi.useRealTimers();
    }
  });

  it('onCountsReset_lockedCopy_isNotTakenOver_andNothingSyncs', async () => {
    const manager = await opened();
    const refresh = vi.fn().mockResolvedValue(true);
    manager.setGroupRefresher(refresh);
    await manager.lockRefused();
    expect(manager.onCountsReset()).toBe(false);
    await wait(policy.membershipFollowMs + 100);
    expect(refresh).not.toHaveBeenCalled();
    expect(server.calls).toHaveLength(0);
  });

  it('onCountsReset_lockedWhileWaiting_syncsNothing', async () => {
    vi.useFakeTimers();
    try {
      const manager = await opened();
      const refresh = vi.fn().mockResolvedValue(true);
      manager.setGroupRefresher(refresh);
      expect(manager.onCountsReset()).toBe(true);
      await manager.lockRefused();
      await vi.advanceTimersByTimeAsync(policy.membershipFollowMs + 50);
      expect(refresh).not.toHaveBeenCalled();
      expect(server.calls).toHaveLength(0);
    } finally {
      vi.useRealTimers();
    }
  });

  it('onCountsReset_closedCopyOrNoRefresher_isNotTakenOver', async () => {
    const closed = make();
    closed.setGroupRefresher(() => Promise.resolve(true));
    expect(closed.onCountsReset()).toBe(false);
    const manager = await opened();
    expect(manager.onCountsReset()).toBe(false);
  });

  it('wipeData_whileWaiting_runsNothing', async () => {
    vi.useFakeTimers();
    try {
      const manager = await opened();
      const refresh = vi.fn().mockResolvedValue(true);
      manager.setGroupRefresher(refresh);
      expect(manager.onCountsReset()).toBe(true);
      await manager.wipeData();
      await vi.advanceTimersByTimeAsync(policy.membershipFollowMs + 50);
      expect(refresh).not.toHaveBeenCalled();
      expect(server.calls).toHaveLength(0);
    } finally {
      vi.useRealTimers();
    }
  });
});

describe('sweeping', () => {
  it('bind_deletesSealedFilesWithoutRowsAndStaleFullImages_withoutTheNetwork', async () => {
    server.set(syncCase('a'));
    const first = make();
    await first.bind('device-1');
    await first.requestSync('open');
    await first.images?.put('/api/images/a-img', new Blob([new Uint8Array(10)], { type: 'image/png' }), 'a');
    await platform.files.write('orphan', new Uint8Array(5));
    await first.store.close();
    clock = new Date(clock.getTime() + 9 * dayMs);
    const second = make();
    await second.bind('device-1');
    const names = (platform.files as unknown as { names: () => string[] }).names();
    expect(names).toEqual([]);
  });

  it('tick_sweepsOffline', async () => {
    const manager = make();
    await manager.bind('device-1');
    server.set(syncCase('a'));
    await manager.requestSync('open');
    await manager.images?.put('/api/images/a-img', new Blob([new Uint8Array(10)], { type: 'image/png' }), 'a');
    clock = new Date(clock.getTime() + 8 * dayMs);
    await manager.tick();
    expect((platform.files as unknown as { names: () => string[] }).names()).toEqual([]);
  });

  it('dropCases_removesTheirFilesToo', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    await manager.images?.put('/api/images/a-img/thumbnails/small', new Blob([new Uint8Array(10)], { type: 'image/png' }), 'a');
    await manager.dropCases(['a']);
    expect((platform.files as unknown as { names: () => string[] }).names()).toEqual([]);
  });
});

describe('the outbox does not block for ever', () => {
  it('requestSync_oneCommentAlwaysAnswered500_isFailedAfterEightAnswers_theRestGoesOut', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.enqueue({ id: 'bad', caseId: 'a', text: 'bad', documentId: null, commentType: null, createdOn: '2026-11-22T09:00:00Z' });
    await manager.enqueue({ id: 'good', caseId: 'a', text: 'good', documentId: null, commentType: null, createdOn: '2026-11-22T09:01:00Z' });
    sendAnswer = () => ({ ok: false, status: 500, code: null, errors: {} });
    const real = sendAnswer;
    sendAnswer = () => (sent.at(-1)?.id === 'good' ? { ok: true, status: 201, data: created() } : real());
    for (let i = 0; i < 9; i++) await manager.requestSync('network');
    const left = await manager.store.outbox();
    expect(left.map((i) => [i.id, i.status])).toEqual([['bad', 'failed']]);
    expect(manager.outboxItems.value.map((i) => i.id)).toEqual(['bad']);
    await manager.discardOutbox('bad');
    expect(manager.outboxItems.value).toEqual([]);
  });

  it('requestSync_429s_doNotCountAsAttempts', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.enqueue({ id: 'x', caseId: 'a', text: 'x', documentId: null, commentType: null, createdOn: clock.toISOString() });
    sendAnswer = () => ({ ok: false, status: 429, code: null, errors: {} });
    for (let i = 0; i < 10; i++) await manager.requestSync('network');
    expect((await manager.store.outbox())[0]?.status).toBe('waiting');
  });
});

describe('review round: wipe, app lock, clock, test setting', () => {
  it('wipeData_destroyFails_isShownAndRetriedAtTheNextStart_otherStepsStillRun', async () => {
    const manager = make();
    await manager.bind('device-1');
    await platform.secureStorage.set('imagekey', 'k');
    await platform.files.write('x', new Uint8Array(2));
    const real = platform.database.destroy.bind(platform.database);
    let fail = true;
    platform.database.destroy = () => (fail ? Promise.reject(new Error('file stays')) : real());
    await manager.wipeData();
    expect(manager.wipeFailed.value).toBe(true);
    expect(await platform.secureStorage.get('wipepending')).toBe('1');
    expect(await platform.secureStorage.get('imagekey')).toBeNull();
    expect((platform.files as unknown as { names: () => string[] }).names()).toEqual([]);

    fail = false;
    const restarted = make();
    await restarted.finishPendingWipe();
    expect(restarted.wipeFailed.value).toBe(false);
    expect(await platform.secureStorage.get('wipepending')).toBeNull();
  });

  it('finishPendingWipe_noMarker_doesNothing', async () => {
    const destroy = vi.spyOn(platform.database, 'destroy');
    await make().finishPendingWipe();
    expect(destroy).not.toHaveBeenCalled();
  });

  it('onActive_clockSetBack_locksAtOnce', async () => {
    const manager = make();
    await manager.bind('device-1');
    await manager.setAppLock(true);
    manager.onActive(false);
    clock = new Date(clock.getTime() - 2 * 3600_000);
    manager.onActive(true);
    expect(manager.appLocked.value).toBe(true);
  });

  it('onActive_curtainGoesUpWhenBackgroundedAndDropsOnAShortReturn', async () => {
    const manager = make();
    await manager.bind('device-1');
    await manager.setAppLock(true);
    manager.onActive(false);
    expect(manager.curtain.value).toBe(true);
    clock = new Date(clock.getTime() + 30_000);
    manager.onActive(true);
    expect(manager.curtain.value).toBe(false);
    expect(manager.appLocked.value).toBe(false);
  });

  it('onActive_lockOff_noCurtain', async () => {
    const manager = make();
    await manager.bind('device-1');
    manager.onActive(false);
    expect(manager.curtain.value).toBe(false);
  });

  it('evaluateLock_clockSetBackAfterTheAppSawALaterTime_gainsNothing', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    clock = new Date(clock.getTime() + 29 * dayMs);
    await manager.evaluateLock();
    expect(manager.readable.value).toBe(true);
    clock = new Date(clock.getTime() + 2 * dayMs);
    await manager.evaluateLock();
    expect(manager.dataLock.value).toBe('sync');
    await manager.requestSync('refresh');
    expect(manager.dataLock.value).toBe('none');
    // The phone's clock goes back below the last sync: judged by the highest time seen, and the last sync is "in the future" by raw time.
    const seen = clock;
    clock = new Date(seen.getTime() - 40 * dayMs);
    await manager.evaluateLock();
    expect(manager.dataLock.value).toBe('sync');
  });

  it('setDebugLockMinutes_aHugeValueIsCappedAtThirtyDays', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    await manager.setDebugLockMinutes(99_999_999);
    expect(manager.lockMinutesOverride.value).toBe(30 * 24 * 60);
    clock = new Date(clock.getTime() + 31 * dayMs);
    await manager.evaluateLock();
    expect(manager.dataLock.value).toBe('sync');
  });
});

describe('the 90-day self-wipe (MOB4A)', () => {
  const endings: string[] = [];
  const makeWithEnd = (): OfflineManager => {
    const manager: OfflineManager = createOfflineManager({
      platform,
      call: server.call,
      sendComment: () => Promise.resolve({ ok: true, status: 201, data: created() }),
      fetchPicture: () => Promise.resolve(null),
      endPairing: () => {
        endings.push('ended');
        return manager.wipeData();
      },
      now: () => clock,
    });
    return manager;
  };
  const after = (ms: number) => (clock = new Date(clock.getTime() + ms));
  const hour = 3_600_000;
  const databaseExists = () => (platform.database as unknown as { exists: () => boolean }).exists();

  async function synced(open: () => OfflineManager = make) {
    server.set(syncCase('a'));
    const manager = open();
    await manager.bind('device-1');
    await manager.requestSync('open');
    return manager;
  }

  it('evaluateLock_89DaysAnd23Hours_keepsTheCopy_90DaysAnd1Hour_wipesItAndEndsThePairing', async () => {
    endings.length = 0;
    const manager = await synced(makeWithEnd);
    after(89 * dayMs + 23 * hour);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('open');
    expect(endings).toEqual([]);

    after(2 * hour);
    await manager.evaluateLock();
    expect(endings).toEqual(['ended']);
    expect(manager.phase.value).toBe('closed');
    expect(manager.hasCopy.value).toBe(false);
    expect(databaseExists()).toBe(false);
    expect(manager.wipeNotice.value).toEqual({ outbox: false });
  });

  it('evaluateLock_withoutAConnection_wipesTheCopyItself', async () => {
    const manager = await synced();
    after(91 * dayMs);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('closed');
    expect(await platform.secureStorage.get('wipepending')).toBeNull();
  });

  it('evaluateLock_aSyncAtDay80_startsTheNinetyDaysAgain', async () => {
    const manager = await synced();
    after(80 * dayMs);
    await manager.requestSync('refresh');
    after(89 * dayMs);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('open');
    after(2 * dayMs);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('closed');
  });

  it('evaluateLock_aSyncThatFailsOffline_doesNotResetIt', async () => {
    const manager = await synced();
    after(91 * dayMs);
    server.failures.push('network');
    await manager.requestSync('refresh');
    expect(manager.phase.value).toBe('closed');
  });

  it('onActive_theAppSawALaterTimeAndTheClockWasSetBack_stillWipes', async () => {
    const manager = await synced();
    after(89 * dayMs);
    await manager.evaluateLock();
    after(2 * dayMs);
    manager.onActive(false);
    clock = new Date(clock.getTime() - 60 * dayMs);
    manager.onActive(true);
    await vi.waitFor(() => expect(manager.phase.value).toBe('closed'));
  });

  it('bind_aLastSyncFromTheFuture_locksButNeverWipes', async () => {
    const first = await synced();
    await first.store.setMeta('lastSyncOn', new Date(clock.getTime() + 3 * dayMs).toISOString());
    await first.store.close();
    const restarted = make();
    await restarted.bind('device-1');
    expect(restarted.phase.value).toBe('open');
    expect(restarted.dataLock.value).toBe('sync');
    expect(restarted.wipeNotice.value).toBeNull();
  });

  it('evaluateLock_aClockSetBackAfterASync_locksButDoesNotWipe_evenFarBack', async () => {
    const manager = await synced();
    after(10 * dayMs);
    await manager.evaluateLock();
    clock = new Date(clock.getTime() - 400 * dayMs);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('open');
    expect(manager.dataLock.value).toBe('sync');
    expect(manager.wipeNotice.value).toBeNull();
  });

  it('evaluateLock_aDamagedLastSyncDate_locksButDoesNotWipe', async () => {
    const first = await synced();
    await first.store.setMeta('lastSyncOn', 'not a date');
    await first.store.close();
    const restarted = make();
    await restarted.bind('device-1');
    expect(restarted.phase.value).toBe('open');
    expect(restarted.dataLock.value).toBe('sync');
    after(400 * dayMs);
    await restarted.evaluateLock();
    expect(restarted.phase.value).toBe('open');
  });

  it('evaluateLock_90RealDaysAfterASetBack_wipesByTheHighestTimeSeen', async () => {
    const manager = await synced();
    after(50 * dayMs);
    await manager.evaluateLock();
    clock = new Date(clock.getTime() - 45 * dayMs);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('open');
    after(46 * dayMs);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('open');
    after(40 * dayMs);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('closed');
  });

  it('bind_aLastSyncOlderThan90Days_wipesAtTheStartOfTheApp_alsoWhileLocked', async () => {
    const first = await synced();
    after(40 * dayMs);
    await first.evaluateLock();
    expect(first.dataLock.value).toBe('sync');
    await first.store.close();
    after(60 * dayMs);
    const restarted = make();
    await restarted.bind('device-1');
    expect(restarted.phase.value).toBe('closed');
  });

  it('countdown_warnsFromDay76_andNamesTheDaysLeft', async () => {
    const manager = await synced();
    after(75 * dayMs);
    await manager.evaluateLock();
    expect(manager.countdown.value?.warn).toBe(false);
    after(2 * dayMs);
    await manager.evaluateLock();
    expect(manager.countdown.value?.warn).toBe(true);
    expect(describeWipe(manager.countdown.value!, false)).toEqual({ key: 'mobile.wipe.warningDays', params: { since: 77, left: 13 } });
    after(12 * dayMs + 12 * hour);
    await manager.evaluateLock();
    expect(describeWipe(manager.countdown.value!, false)).toEqual({ key: 'mobile.wipe.warningLastDay', params: { since: 89, left: 1 } });
  });

  it('countdown_whileTheThirtyDayLockIsShown_hasTheNumbersButNoWarningWindowYet', async () => {
    const manager = await synced();
    after(31 * dayMs);
    await manager.evaluateLock();
    expect(manager.dataLock.value).toBe('sync');
    expect(describeWipe(manager.countdown.value!, false)).toEqual({ key: 'mobile.wipe.warningDays', params: { since: 31, left: 59 } });
    expect(manager.countdown.value?.warn).toBe(false);
  });

  it('wipe_withAnUnsentComment_theNoticeSaysSoAsOneBoolean', async () => {
    const manager = await synced();
    await manager.enqueue({ id: 'g1', caseId: 'a', text: 'secret text', documentId: null, commentType: null, createdOn: clock.toISOString() });
    after(91 * dayMs);
    await manager.evaluateLock();
    expect(manager.wipeNotice.value).toEqual({ outbox: true });
    expect(await platform.secureStorage.get('wipenotice')).toBe('1');
    const again = make();
    await again.finishPendingWipe();
    expect(again.wipeNotice.value).toEqual({ outbox: true });
  });

  it('wipe_cutShort_isFinishedAtTheNextStartAndTheNoticeSurvives', async () => {
    const manager = await synced();
    await manager.enqueue({ id: 'g1', caseId: 'a', text: 'x', documentId: null, commentType: null, createdOn: clock.toISOString() });
    const real = platform.database.destroy.bind(platform.database);
    let fail = true;
    platform.database.destroy = () => (fail ? Promise.reject(new Error('file stays')) : real());
    after(91 * dayMs);
    await manager.evaluateLock();
    expect(manager.wipeFailed.value).toBe(true);
    expect(await platform.secureStorage.get('wipepending')).toBe('1');
    expect(await platform.secureStorage.get('wipenotice')).toBe('1');

    fail = false;
    const restarted = make();
    await restarted.finishPendingWipe();
    expect(restarted.wipeFailed.value).toBe(false);
    expect(await platform.secureStorage.get('wipepending')).toBeNull();
    expect(restarted.wipeNotice.value).toEqual({ outbox: true });
    expect(databaseExists()).toBe(false);
  });

  it('wipe_everythingGoes_butTheNoticeStaysUntilThePhoneIsPairedAgain', async () => {
    const manager = await synced();
    await platform.secureStorage.set('imagekey', 'k');
    await platform.files.write('x', new Uint8Array(2));
    await manager.setAppLock(true);
    await manager.setDebugWipeMinutes(60);
    after(61 * 60_000);
    await manager.evaluateLock();
    expect(await platform.secureStorage.get('imagekey')).toBeNull();
    expect(await platform.secureStorage.get('applock')).toBeNull();
    expect(await platform.secureStorage.get('debugwipe')).toBeNull();
    expect((platform.files as unknown as { names: () => string[] }).names()).toEqual([]);
    expect(await platform.secureStorage.get('wipenotice')).toBe('0');

    const paired = make();
    await paired.bind('device-2');
    expect(paired.wipeNotice.value).toBeNull();
    expect(await platform.secureStorage.get('wipenotice')).toBeNull();
  });

  it('wipe_twoChecksAtOnce_endThePairingOnce', async () => {
    endings.length = 0;
    const manager = await synced(makeWithEnd);
    after(91 * dayMs);
    await Promise.all([manager.evaluateLock(), manager.evaluateLock(), manager.tick()]);
    expect(endings).toEqual(['ended']);
  });

  it('setDebugWipeMinutes_shortensTheTimeAndTheWarningScalesWithIt', async () => {
    const manager = await synced();
    await manager.setDebugWipeMinutes(100);
    after(80 * 60_000);
    await manager.evaluateLock();
    expect(manager.countdown.value?.warn).toBe(false);
    after(10 * 60_000);
    await manager.evaluateLock();
    expect(manager.countdown.value?.warn).toBe(true);
    expect(describeWipe(manager.countdown.value!, true).key).toBe('mobile.wipe.warningMinutes');
    after(11 * 60_000);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('closed');
  });

  it('setDebugWipeMinutes_aHugeValueIsCappedAtNinetyDays_andItSurvivesARestart', async () => {
    const manager = await synced();
    await manager.setDebugWipeMinutes(99_999_999);
    expect(manager.wipeMinutesOverride.value).toBe(90 * 24 * 60);
    await manager.store.close();
    const restarted = make();
    await restarted.bind('device-1');
    expect(restarted.wipeMinutesOverride.value).toBe(90 * 24 * 60);
    after(91 * dayMs);
    await restarted.evaluateLock();
    expect(restarted.phase.value).toBe('closed');
  });

  it('evaluateLock_neverSynced_hasNoCountdownAndNeverWipes', async () => {
    const manager = make();
    await manager.bind('device-1');
    after(400 * dayMs);
    await manager.evaluateLock();
    expect(manager.countdown.value).toBeNull();
    expect(manager.phase.value).toBe('open');
  });
});

describe('the review round of MOB4A', () => {
  const after = (ms: number) => (clock = new Date(clock.getTime() + ms));
  const databaseExists = () => (platform.database as unknown as { exists: () => boolean }).exists();

  it('runFull_aClockOnceFarAheadThenCorrected_aConfirmingSyncNeitherWipesNorLocks', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    after(200 * dayMs);
    await manager.requestSync('open');
    await manager.evaluateLock();
    after(-199 * dayMs);
    await manager.evaluateLock();
    expect(manager.dataLock.value).toBe('sync');
    expect(manager.phase.value).toBe('open');

    await manager.requestSync('refresh');
    expect(manager.dataLock.value).toBe('none');
    after(2 * 60_000);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('open');
    expect(manager.dataLock.value).toBe('none');
  });

  it('doSelfWipe_aForegroundSyncRightAfterTheResume_findsNoScheduler_andDoesNotThrow', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    after(91 * dayMs);
    manager.onActive(false);
    manager.onActive(true);
    await expect(manager.requestSync('foreground')).resolves.toBeNull();
    await vi.waitFor(() => expect(manager.phase.value).toBe('closed'));
  });

  it('runFull_aSyncThatFailsAfterItsLastPageWasStored_memoryFollowsTheDatabase', async () => {
    server.set(syncCase('a'));
    const manager = make();
    await manager.bind('device-1');
    await manager.requestSync('open');
    after(10 * dayMs);
    await manager.store.setMeta('lastSyncOn', clock.toISOString());
    server.failures.push('network');
    await manager.requestSync('refresh');
    expect(manager.lastSyncOn.value).toBe(clock.toISOString());
  });

  it('doSelfWipe_endingThePairingThrows_theCopyIsWipedAllTheSame', async () => {
    server.set(syncCase('a'));
    const manager: OfflineManager = createOfflineManager({
      platform,
      call: server.call,
      sendComment: () => Promise.resolve({ ok: true, status: 201, data: created() }),
      fetchPicture: () => Promise.resolve(null),
      endPairing: () => Promise.reject(new Error('secure storage failed')),
      now: () => clock,
    });
    await manager.bind('device-1');
    await manager.requestSync('open');
    after(91 * dayMs);
    await manager.evaluateLock();
    expect(manager.phase.value).toBe('closed');
    expect((platform.database as unknown as { exists: () => boolean }).exists()).toBe(false);
    expect(databaseExists()).toBe(false);
  });
});
