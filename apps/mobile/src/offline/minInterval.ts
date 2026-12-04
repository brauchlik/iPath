// Runs an action at once when it was not run for a while, and at most once per interval after that: requests inside the interval are
// merged into one run when it ends (so the last request is never lost, and nothing runs when none came). Timers only, no clock, so a clock
// that jumps changes nothing. Pure (the timer is injected); used to space the syncs that "counts-reset" starts (manager.ts).
export interface MinInterval {
  request: () => void;
  // Forgets the waiting run and the interval; the next request runs at once.
  cancel: () => void;
}

export function createMinInterval(deps: {
  run: () => void;
  minMs: number;
  setTimer?: (handler: () => void, ms: number) => unknown;
  clearTimer?: (handle: unknown) => void;
}): MinInterval {
  const setTimer = deps.setTimer ?? ((handler, ms) => setTimeout(handler, ms));
  const clearTimer = deps.clearTimer ?? ((handle) => clearTimeout(handle as ReturnType<typeof setTimeout>));
  let timer: unknown = null;
  let waiting = false;

  function start(): void {
    deps.run();
    timer = setTimer(() => {
      timer = null;
      if (!waiting) return;
      waiting = false;
      start();
    }, deps.minMs);
  }

  return {
    request() {
      if (timer !== null) waiting = true;
      else start();
    },
    cancel() {
      if (timer !== null) clearTimer(timer);
      timer = null;
      waiting = false;
    },
  };
}
