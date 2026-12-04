import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { startPolling, type PollerEnvironment } from '../../src/notifications/poller';

// N1a: the bell refreshes about every 60 s and on focus, never while the tab is hidden.
function fakeEnvironment() {
  const listeners = new Map<string, Set<() => void>>();
  const on = (type: string, handler: () => void) => {
    if (!listeners.has(type)) listeners.set(type, new Set());
    listeners.get(type)!.add(handler);
  };
  const off = (type: string, handler: () => void) => listeners.get(type)?.delete(handler);
  const state = { hidden: false };
  const env: PollerEnvironment = {
    document: {
      get hidden() {
        return state.hidden;
      },
      addEventListener: on as Document['addEventListener'],
      removeEventListener: off as Document['removeEventListener'],
    },
    window: { addEventListener: on as Window['addEventListener'], removeEventListener: off as Window['removeEventListener'] },
    setInterval: (handler, ms) => setInterval(handler, ms),
    clearInterval: (handle) => clearInterval(handle as ReturnType<typeof setInterval>),
  };
  const fire = (type: string) => listeners.get(type)?.forEach((handler) => handler());
  const count = (type: string) => listeners.get(type)?.size ?? 0;
  return { env, state, fire, count };
}

describe('startPolling', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('ticks at once and then every interval while visible', async () => {
    const { env } = fakeEnvironment();
    const tick = vi.fn();

    const stop = startPolling(tick, 60_000, env);
    await vi.advanceTimersByTimeAsync(0);
    expect(tick).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(59_999);
    expect(tick).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(1);
    expect(tick).toHaveBeenCalledTimes(2);
    await vi.advanceTimersByTimeAsync(120_000);
    expect(tick).toHaveBeenCalledTimes(4);
    stop();
  });

  it('ticks when the window gets the focus', async () => {
    const { env, fire } = fakeEnvironment();
    const tick = vi.fn();
    const stop = startPolling(tick, 60_000, env);
    await vi.advanceTimersByTimeAsync(0);

    fire('focus');
    await vi.advanceTimersByTimeAsync(0);

    expect(tick).toHaveBeenCalledTimes(2);
    stop();
  });

  it('pauses while the tab is hidden and ticks at once when it is visible again', async () => {
    const { env, state, fire } = fakeEnvironment();
    const tick = vi.fn();
    const stop = startPolling(tick, 60_000, env);
    await vi.advanceTimersByTimeAsync(0);

    state.hidden = true;
    fire('visibilitychange');
    await vi.advanceTimersByTimeAsync(10 * 60_000);
    fire('focus');
    await vi.advanceTimersByTimeAsync(0);
    expect(tick).toHaveBeenCalledTimes(1);

    state.hidden = false;
    fire('visibilitychange');
    await vi.advanceTimersByTimeAsync(0);
    expect(tick).toHaveBeenCalledTimes(2);
    await vi.advanceTimersByTimeAsync(60_000);
    expect(tick).toHaveBeenCalledTimes(3);
    stop();
  });

  it('does not tick at start in a hidden tab', async () => {
    const { env, state } = fakeEnvironment();
    state.hidden = true;
    const tick = vi.fn();

    const stop = startPolling(tick, 60_000, env);
    await vi.advanceTimersByTimeAsync(5 * 60_000);

    expect(tick).not.toHaveBeenCalled();
    stop();
  });

  it('runs one tick at a time and survives a failing one', async () => {
    const { env, fire } = fakeEnvironment();
    let release: () => void = () => {};
    const tick = vi.fn(() => new Promise<void>((resolve) => { release = resolve; }));
    const stop = startPolling(tick, 60_000, env);
    await vi.advanceTimersByTimeAsync(0);

    fire('focus');
    await vi.advanceTimersByTimeAsync(60_000);
    expect(tick).toHaveBeenCalledTimes(1);

    release();
    await vi.advanceTimersByTimeAsync(0);
    tick.mockImplementationOnce(() => Promise.reject(new Error('offline')));
    fire('focus');
    await vi.advanceTimersByTimeAsync(0);
    tick.mockImplementation(() => Promise.resolve());
    fire('focus');
    await vi.advanceTimersByTimeAsync(0);
    expect(tick).toHaveBeenCalledTimes(3);
    stop();
  });

  it('stops: no more ticks and no listeners left', async () => {
    const { env, fire, count } = fakeEnvironment();
    const tick = vi.fn();
    const stop = startPolling(tick, 60_000, env);
    await vi.advanceTimersByTimeAsync(0);

    stop();
    fire('focus');
    await vi.advanceTimersByTimeAsync(5 * 60_000);

    expect(tick).toHaveBeenCalledTimes(1);
    expect(count('focus') + count('visibilitychange')).toBe(0);
  });
});
