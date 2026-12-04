import { describe, expect, it, vi } from 'vitest';
import { createMinInterval } from '../../src/offline/minInterval';

function timers() {
  const pending: { handler: () => void; ms: number; cancelled: boolean }[] = [];
  return {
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

describe('the minimum interval', () => {
  it('request_afterAnIdlePeriod_runsAtOnce', () => {
    const t = timers();
    const run = vi.fn();
    createMinInterval({ run, minMs: 60_000, ...t }).request();
    expect(run).toHaveBeenCalledTimes(1);
  });

  it('request_manyInsideTheInterval_areOneRunWhenItEnds_andNotOneMore', () => {
    const t = timers();
    const run = vi.fn();
    const gate = createMinInterval({ run, minMs: 60_000, ...t });
    gate.request();
    for (let i = 0; i < 25; i++) gate.request();
    expect(run).toHaveBeenCalledTimes(1);
    t.fire();
    expect(run).toHaveBeenCalledTimes(2);
    // That run starts a new interval of its own; with nothing asked meanwhile the end of it runs nothing.
    t.fire();
    expect(run).toHaveBeenCalledTimes(2);
    expect(t.armed()).toBe(0);
    gate.request();
    expect(run).toHaveBeenCalledTimes(3);
  });

  it('cancel_forgetsTheWaitingRun_andTheNextRequestRunsAtOnce', () => {
    const t = timers();
    const run = vi.fn();
    const gate = createMinInterval({ run, minMs: 60_000, ...t });
    gate.request();
    gate.request();
    gate.cancel();
    expect(t.armed()).toBe(0);
    expect(run).toHaveBeenCalledTimes(1);
    gate.request();
    expect(run).toHaveBeenCalledTimes(2);
  });
});
