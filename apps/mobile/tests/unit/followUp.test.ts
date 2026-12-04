import { describe, expect, it, vi } from 'vitest';
import { createFollowUp } from '../../src/offline/followUp';

function timers() {
  const pending: { handler: () => void; ms: number; cancelled: boolean }[] = [];
  return {
    pending,
    setTimer: (handler: () => void, ms: number) => {
      const timer = { handler, ms, cancelled: false };
      pending.push(timer);
      return timer;
    },
    clearTimer: (handle: unknown) => {
      (handle as { cancelled: boolean }).cancelled = true;
    },
    fire: () => {
      const timer = pending.find((t) => !t.cancelled);
      pending.splice(pending.indexOf(timer!), 1);
      timer!.handler();
    },
    armed: () => pending.filter((t) => !t.cancelled).length,
  };
}

function deferred() {
  let resolve!: () => void;
  const promise = new Promise<void>((r) => (resolve = r));
  return { promise, resolve };
}

describe('the follow-up', () => {
  it('trigger_aBurst_isOneRunAfterTheWait', async () => {
    const t = timers();
    const run = vi.fn().mockResolvedValue(undefined);
    const followUp = createFollowUp({ run, delayMs: 1500, ...t });
    for (let i = 0; i < 20; i++) followUp.trigger();
    expect(t.armed()).toBe(1);
    expect(t.pending[0]?.ms).toBe(1500);
    expect(run).not.toHaveBeenCalled();
    t.fire();
    await Promise.resolve();
    expect(run).toHaveBeenCalledTimes(1);
  });

  it('trigger_aDelayFromAFunction_isAskedForEachWaitAndNotForEachTrigger', async () => {
    const t = timers();
    const delays = [1700, 4100];
    const delay = vi.fn(() => delays.shift() ?? 0);
    const followUp = createFollowUp({ run: () => Promise.resolve(), delayMs: delay, ...t });
    for (let i = 0; i < 5; i++) followUp.trigger();
    expect(delay).toHaveBeenCalledTimes(1);
    expect(t.pending[0]?.ms).toBe(1700);
    t.fire();
    await Promise.resolve();
    await Promise.resolve();
    followUp.trigger();
    expect(t.pending.find((x) => !x.cancelled)?.ms).toBe(4100);
  });

  it('trigger_whileRunning_leadsToExactlyOneMoreRunAfterIt_neverTwoAtOnce', async () => {
    const t = timers();
    const gate = deferred();
    const run = vi.fn().mockReturnValueOnce(gate.promise).mockResolvedValue(undefined);
    const followUp = createFollowUp({ run, delayMs: 10, ...t });
    followUp.trigger();
    t.fire();
    expect(run).toHaveBeenCalledTimes(1);
    followUp.trigger();
    followUp.trigger();
    followUp.trigger();
    expect(t.armed()).toBe(0);
    gate.resolve();
    await gate.promise;
    await Promise.resolve();
    expect(t.armed()).toBe(1);
    t.fire();
    await Promise.resolve();
    expect(run).toHaveBeenCalledTimes(2);
    expect(t.armed()).toBe(0);
  });

  it('trigger_afterAFailedRun_isNotRetriedByItself_butTheNextTriggerRuns', async () => {
    const t = timers();
    const run = vi.fn().mockRejectedValueOnce(new Error('boom')).mockResolvedValue(undefined);
    const followUp = createFollowUp({ run, delayMs: 10, ...t });
    followUp.trigger();
    t.fire();
    await Promise.resolve();
    await Promise.resolve();
    expect(t.armed()).toBe(0);
    followUp.trigger();
    t.fire();
    await Promise.resolve();
    expect(run).toHaveBeenCalledTimes(2);
  });

  it('cancel_whileWaiting_runsNothing_andALaterTriggerStartsAgain', async () => {
    const t = timers();
    const run = vi.fn().mockResolvedValue(undefined);
    const followUp = createFollowUp({ run, delayMs: 10, ...t });
    followUp.trigger();
    followUp.cancel();
    expect(t.armed()).toBe(0);
    expect(run).not.toHaveBeenCalled();
    followUp.trigger();
    expect(t.armed()).toBe(1);
  });
});
