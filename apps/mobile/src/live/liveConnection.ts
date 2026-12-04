import { openLiveStream, type EventSourceLike, type LiveHandlers, type StreamState } from '@ui/notifications/liveStream';
import type { FetchEventStream, StreamFailure } from './fetchStream';

// The rules for the stream on a flaky mobile link (plan section 11, item 2):
//  - it is open only while the app is in front (closed in the background, opened again on return);
//  - after a drop the next try waits: 2 s, doubling to 60 s, with jitter (so many phones do not return together);
//  - 429 (the server allows 10 opens a minute) waits at least a minute or the Retry-After, 503 at least 30 s;
//  - 401 and 403 end it (the connection screen takes over);
//  - "replaced" (another stream of this device took over) is not fought: no retry until the app comes to the front again;
//  - while it is down, a poll every minute keeps the numbers fresh.
// retryAfterCapMs: a Retry-After above 24.8 days would overflow the timer and fire at once, so no header can make it longer than this (or a loop).
export const backoff = { baseMs: 2_000, maxMs: 60_000, rateLimitedMs: 60_000, unavailableMs: 30_000, pollMs: 60_000, retryAfterCapMs: 5 * 60_000 };

export function nextDelay(attempt: number, failure: StreamFailure | null, random: () => number): number | null {
  if (failure?.status === 401 || failure?.status === 403) return null;
  const jitter = 0.5 + random() * 0.5;
  const exponential = Math.min(backoff.maxMs, backoff.baseMs * 2 ** attempt) * jitter;
  const wait = Math.min((failure?.retryAfterSeconds ?? 0) * 1000, backoff.retryAfterCapMs);
  if (failure?.status === 429) return Math.max(wait, backoff.rateLimitedMs * jitter, exponential);
  if (failure?.status === 503) return Math.max(wait, backoff.unavailableMs * jitter, exponential);
  return Math.max(wait, exponential);
}

export interface LiveDeps {
  handlers: LiveHandlers;
  connect: () => FetchEventStream;
  poll?: () => void;
  setTimer?: (handler: () => void, ms: number) => unknown;
  clearTimer?: (handle: unknown) => void;
  random?: () => number;
  onRefused?: () => void;
}

export function createLiveConnection(deps: LiveDeps) {
  const setTimer = deps.setTimer ?? ((handler, ms) => setTimeout(handler, ms));
  const clearTimer = deps.clearTimer ?? ((handle) => clearTimeout(handle as ReturnType<typeof setTimeout>));
  const random = deps.random ?? Math.random;
  let active = false;
  let attempt = 0;
  let wasDown = false;
  let retryTimer: unknown = null;
  let pollTimer: unknown = null;
  let closeCurrent: (() => void) | null = null;
  let current: FetchEventStream | null = null;
  let state: StreamState = 'down';

  function setState(next: StreamState) {
    state = next;
    deps.handlers.state?.(next);
  }

  function stopPolling() {
    if (pollTimer !== null) clearTimer(pollTimer);
    pollTimer = null;
  }

  function startPolling() {
    if (pollTimer !== null || !deps.poll) return;
    const tick = () => {
      deps.poll?.();
      pollTimer = setTimer(tick, backoff.pollMs);
    };
    pollTimer = setTimer(tick, backoff.pollMs);
  }

  function dropCurrent() {
    closeCurrent?.();
    closeCurrent = null;
    current = null;
  }

  function connect() {
    retryTimer = null;
    if (!active) return;
    const stream = deps.connect();
    current = stream;
    closeCurrent = openLiveStream(
      {
        ...deps.handlers,
        state: (next) => {
          if (stream !== current) return;
          if (next === 'open') {
            attempt = 0;
            stopPolling();
            setState('open');
            if (wasDown) deps.handlers.reconnected?.();
            wasDown = false;
          } else if (next === 'replaced') {
            dropCurrent();
            wasDown = true;
            setState('replaced');
            startPolling();
          } else {
            const failure = stream.lastFailure;
            dropCurrent();
            wasDown = true;
            setState('down');
            const wait = nextDelay(attempt, failure, random);
            attempt += 1;
            if (wait === null) {
              active = false;
              deps.onRefused?.();
              return;
            }

            startPolling();
            retryTimer = setTimer(connect, wait);
          }
        },
      },
      () => stream as EventSourceLike,
    );
  }

  return {
    // The app came to the front (or was paired): one stream, unless one is open or waiting to retry.
    start() {
      if (active) return;
      active = true;
      attempt = 0;
      connect();
    },
    // The app went to the background (or was unpaired): nothing stays open, nothing retries, nothing polls.
    stop() {
      if (active) wasDown = true;
      active = false;
      if (retryTimer !== null) clearTimer(retryTimer);
      retryTimer = null;
      stopPolling();
      dropCurrent();
      if (state !== 'down') setState('down');
    },
    get state() {
      return state;
    },
  };
}

export type LiveConnection = ReturnType<typeof createLiveConnection>;
