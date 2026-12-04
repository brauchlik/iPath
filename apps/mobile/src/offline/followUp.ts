// A burst of triggers becomes one run: the first trigger starts a short wait, the ones that arrive during it are merged into it, and a trigger that arrives
// while the run is going leads to exactly one more run after it (the change it names may have come after the run read its data). Never two runs at once.
// Pure (the timer is injected), used for the membership follow-up of the offline copy (manager.ts).
export interface FollowUp {
  trigger: () => void;
  // Nothing waits or runs again after this (wipe, sign-out); a run that is going finishes by itself.
  cancel: () => void;
}

export function createFollowUp(deps: {
  run: () => Promise<unknown>;
  // The wait; a function is asked once for each wait (a random extra so that many phones do not act at the same instant).
  delayMs: number | (() => number);
  setTimer?: (handler: () => void, ms: number) => unknown;
  clearTimer?: (handle: unknown) => void;
}): FollowUp {
  const setTimer = deps.setTimer ?? ((handler, ms) => setTimeout(handler, ms));
  const clearTimer = deps.clearTimer ?? ((handle) => clearTimeout(handle as ReturnType<typeof setTimeout>));
  let timer: unknown = null;
  let running = false;
  let again = false;
  let cancelled = false;

  function arm(): void {
    if (timer !== null || cancelled) return;
    timer = setTimer(() => {
      timer = null;
      void go();
    }, typeof deps.delayMs === 'function' ? deps.delayMs() : deps.delayMs);
  }

  async function go(): Promise<void> {
    running = true;
    try {
      await deps.run();
    } catch {
      // A failed run is not retried here: the next event, the next scheduled sync or a reconnect does it. Nothing is logged.
    } finally {
      running = false;
    }

    if (again) {
      again = false;
      arm();
    }
  }

  return {
    trigger() {
      cancelled = false;
      if (running) again = true;
      else arm();
    },
    cancel() {
      cancelled = true;
      again = false;
      if (timer !== null) clearTimer(timer);
      timer = null;
    },
  };
}
