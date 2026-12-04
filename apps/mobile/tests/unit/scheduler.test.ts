import { describe, expect, it, vi } from 'vitest';
import { createScheduler } from '../../src/offline/scheduler';
import type { SyncOutcome } from '../../src/offline/syncEngine';

const ok: SyncOutcome = { ok: true, changed: [], removed: [], first: false };

function deferred() {
  let resolve!: (value: SyncOutcome) => void;
  const promise = new Promise<SyncOutcome>((r) => (resolve = r));
  return { promise, resolve };
}

describe('the scheduler', () => {
  it('request_whileRunning_mergesAllTriggersIntoOneFollowUp', async () => {
    const gate = deferred();
    const run = vi.fn().mockReturnValueOnce(gate.promise).mockResolvedValue(ok);
    const scheduler = createScheduler({ run, now: () => 0 });
    const first = scheduler.request('open');
    void scheduler.request('network');
    void scheduler.request('live');
    void scheduler.request('refresh');
    expect(run).toHaveBeenCalledTimes(1);
    gate.resolve(ok);
    await first;
    expect(run).toHaveBeenCalledTimes(2);
    expect(scheduler.busy).toBe(false);
  });

  it('request_after429_waitsForRetryAfterThenRunsOnce', async () => {
    let now = 0;
    const timers: { handler: () => void; ms: number }[] = [];
    const run = vi.fn().mockResolvedValueOnce({ ok: false, reason: 'rateLimited', retryAfterMs: 30_000 }).mockResolvedValue(ok);
    const scheduler = createScheduler({ run, now: () => now, setTimer: (handler, ms) => timers.push({ handler, ms }) });
    await scheduler.request('open');
    expect(scheduler.blockedUntil).toBe(30_000);
    now = 5_000;
    expect(await scheduler.request('refresh')).toBeNull();
    await scheduler.request('network');
    expect(run).toHaveBeenCalledTimes(1);
    expect(timers.length).toBeGreaterThan(0);
    expect(timers).toHaveLength(1);
    expect(timers[0]!.ms).toBe(30_000);
    now = 31_000;
    timers[0]!.handler();
    await Promise.resolve();
    expect(run).toHaveBeenCalledTimes(2);
  });

  it('block_hugeWait_isCapped', () => {
    const scheduler = createScheduler({ run: () => Promise.resolve(ok), now: () => 1000 });
    scheduler.block(99_999_999_999);
    expect(scheduler.blockedUntil).toBe(1000 + 15 * 60_000);
  });

  it('request_afterStop_doesNothing', async () => {
    const run = vi.fn().mockResolvedValue(ok);
    const scheduler = createScheduler({ run, now: () => 0 });
    scheduler.stop();
    expect(await scheduler.request('open')).toBeNull();
    expect(run).not.toHaveBeenCalled();
  });

  it('onOutcome_isCalledForEveryRun', async () => {
    const seen: SyncOutcome[] = [];
    const scheduler = createScheduler({ run: () => Promise.resolve(ok), now: () => 0, onOutcome: (o) => seen.push(o) });
    await scheduler.request('open');
    await scheduler.request('refresh');
    expect(seen).toHaveLength(2);
  });
});
