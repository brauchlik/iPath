import { policy } from './policy';
import type { SyncOutcome } from './syncEngine';

export interface SchedulerDeps {
  // One full sync (outbox first, then the engine); the scheduler never runs two at once.
  run: () => Promise<SyncOutcome>;
  now: () => number;
  setTimer?: (handler: () => void, ms: number) => unknown;
  clearTimer?: (handle: unknown) => void;
  onOutcome?: (outcome: SyncOutcome) => void;
}

export type Trigger = 'open' | 'foreground' | 'network' | 'refresh' | 'write' | 'live';

// One sync at a time. A trigger that arrives while one runs is merged into a single follow-up run (not one per trigger). After a 429 nothing
// is sent until the wait is over (the Retry-After, else a minute); a trigger inside the wait only makes sure one run happens when it ends.
// Pull-to-refresh is the person's own request and is answered with the outcome; the others are fire and forget.
export function createScheduler(deps: SchedulerDeps) {
  const setTimer = deps.setTimer ?? ((handler, ms) => setTimeout(handler, ms));
  const clearTimer = deps.clearTimer ?? ((handle) => clearTimeout(handle as ReturnType<typeof setTimeout>));
  let running: Promise<SyncOutcome> | null = null;
  let again = false;
  let blockedUntil = 0;
  let timer: unknown = null;
  let stopped = false;
  let lastTrigger: Trigger | null = null;

  function wait(): void {
    if (timer !== null || stopped) return;
    timer = setTimer(() => {
      timer = null;
      void request('network');
    }, Math.max(0, blockedUntil - deps.now()));
  }

  async function execute(): Promise<SyncOutcome> {
    let outcome: SyncOutcome;
    do {
      again = false;
      outcome = await deps.run();
      if (!outcome.ok && outcome.reason === 'rateLimited') {
        blockedUntil = deps.now() + Math.min(outcome.retryAfterMs, policy.retryAfterCapMs);
        again = false;
      }

      deps.onOutcome?.(outcome);
    } while (again && !stopped && deps.now() >= blockedUntil);
    if (!outcome.ok && outcome.reason === 'rateLimited') wait();
    return outcome;
  }

  async function request(trigger: Trigger): Promise<SyncOutcome | null> {
    if (stopped) return null;
    lastTrigger = trigger;
    if (running) {
      again = true;
      return running;
    }

    if (deps.now() < blockedUntil) {
      wait();
      return null;
    }

    running = execute().finally(() => {
      running = null;
    });
    return running;
  }

  return {
    request,
    stop() {
      stopped = true;
      if (timer !== null) clearTimer(timer);
      timer = null;
    },
    // A 429 the scheduler did not see itself (a fetch for one case): nothing is sent until the wait is over.
    block(ms: number) {
      blockedUntil = Math.max(blockedUntil, deps.now() + Math.min(ms, policy.retryAfterCapMs));
    },
    resume() {
      stopped = false;
    },
    get lastTrigger() {
      return lastTrigger;
    },
    get busy() {
      return running !== null;
    },
    get blockedUntil() {
      return blockedUntil;
    },
  };
}

export type Scheduler = ReturnType<typeof createScheduler>;
