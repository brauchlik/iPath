// The bell's refresh (N1a, no live stream yet): run `tick` now, then about every `intervalMs` while the tab is visible, at once when
// the tab becomes visible again or the window gets the focus, and never while the tab is hidden. One tick at a time: a tick that
// is still running swallows the next one. The returned function stops everything.
export interface PollerEnvironment {
  document: Pick<Document, 'hidden' | 'addEventListener' | 'removeEventListener'>;
  window: Pick<Window, 'addEventListener' | 'removeEventListener'>;
  setInterval: (handler: () => void, ms: number) => unknown;
  clearInterval: (handle: unknown) => void;
}

export const defaultPollInterval = 60_000;

function browserEnvironment(): PollerEnvironment {
  return {
    document,
    window,
    setInterval: (handler, ms) => window.setInterval(handler, ms),
    clearInterval: (handle) => window.clearInterval(handle as number),
  };
}

export function startPolling(tick: () => Promise<unknown> | unknown, intervalMs = defaultPollInterval, env: PollerEnvironment = browserEnvironment()): () => void {
  let timer: unknown = null;
  let running = false;
  let stopped = false;

  async function run() {
    if (stopped || running || env.document.hidden) return;
    running = true;
    try {
      await tick();
    } catch {
      // A failed refresh shows the last count; the next tick tries again.
    } finally {
      running = false;
    }
  }

  function arm() {
    if (timer === null && !env.document.hidden) {
      timer = env.setInterval(() => void run(), intervalMs);
    }
  }

  function disarm() {
    if (timer !== null) {
      env.clearInterval(timer);
      timer = null;
    }
  }

  function onVisibility() {
    if (env.document.hidden) {
      disarm();
      return;
    }

    void run();
    arm();
  }

  function onFocus() {
    void run();
  }

  env.document.addEventListener('visibilitychange', onVisibility);
  env.window.addEventListener('focus', onFocus);
  void run();
  arm();

  return () => {
    stopped = true;
    disarm();
    env.document.removeEventListener('visibilitychange', onVisibility);
    env.window.removeEventListener('focus', onFocus);
  };
}
