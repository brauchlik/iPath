import type { NotificationKind, UnreadCount } from '../api/types';

// The live bell (N1b, rule table S): one EventSource on the caller's own stream. "count" carries the unread counts, "notification"
// the id and kind of a new row (never its content: the list is fetched through the API), "replaced" means another tab of the same
// account took this stream's place (then this tab stays on the poll). The browser reconnects by itself after a dropped connection;
// a refused one (signed out, cannot act) stays closed, and the 60 s poll goes on in either case.
//
// LIVE1: four more events, ids and kind only (never content): "case-posted" and "comment-posted" name the group and the case,
// "case-visited" the case (the caller's own other tab opened it), "counts-reset" nothing (membership changed: take a new snapshot).
// UPLOAD2: "case-files-changed" names the group and the case: a file or folder was stored in or removed from it (by any route, an upload link included), so an open page of that case refetches.
// The client then refetches; it never changes a number by itself. `reconnected` fires when the browser's own reconnect succeeded
// (the next "count" is the first event of the new stream), `state` tells whether the stream is up, so the page can fall back to a poll.
export type LiveEvent =
  | { type: 'case-posted'; groupId: string; caseId: string }
  | { type: 'comment-posted'; groupId: string; caseId: string }
  | { type: 'case-visited'; caseId: string }
  | { type: 'case-files-changed'; groupId: string; caseId: string }
  | { type: 'counts-reset' };

export type StreamState = 'open' | 'down' | 'replaced';

export interface LiveHandlers {
  count: (counts: UnreadCount) => void;
  notification: (row: { id: string; kind: NotificationKind }) => void;
  live?: (event: LiveEvent) => void;
  reconnected?: () => void;
  state?: (state: StreamState) => void;
}

export interface EventSourceLike {
  addEventListener: (type: string, listener: (event: MessageEvent<string>) => void) => void;
  close: () => void;
}

export const streamPath = '/api/notifications/stream';

function parse<T>(event: MessageEvent<string>): T | null {
  try {
    return JSON.parse(event.data) as T;
  } catch {
    return null;
  }
}

export function openLiveStream(
  handlers: LiveHandlers,
  create: (url: string) => EventSourceLike | null = (url) => (typeof EventSource === 'undefined' ? null : new EventSource(url)),
): () => void {
  const source = create(streamPath);
  if (!source) {
    handlers.state?.('down');
    return () => {};
  }

  let closed = false;
  const close = () => {
    if (closed) return;
    closed = true;
    source.close();
  };

  source.addEventListener('count', (event) => {
    const counts = parse<UnreadCount>(event);
    if (!closed && counts) handlers.count(counts);
  });
  source.addEventListener('notification', (event) => {
    const row = parse<{ id: string; kind: NotificationKind }>(event);
    if (!closed && row) handlers.notification(row);
  });
  source.addEventListener('replaced', () => {
    if (!closed) handlers.state?.('replaced');
    close();
  });
  const names = ['case-posted', 'comment-posted', 'case-files-changed'] as const;
  for (const type of names) {
    source.addEventListener(type, (event) => {
      const ids = parse<{ groupId?: string; caseId?: string }>(event);
      if (!closed && typeof ids?.groupId === 'string' && typeof ids.caseId === 'string') handlers.live?.({ type, groupId: ids.groupId, caseId: ids.caseId });
    });
  }

  source.addEventListener('case-visited', (event) => {
    const ids = parse<{ caseId?: string }>(event);
    if (!closed && typeof ids?.caseId === 'string') handlers.live?.({ type: 'case-visited', caseId: ids.caseId });
  });
  source.addEventListener('counts-reset', () => {
    if (!closed) handlers.live?.({ type: 'counts-reset' });
  });
  let dropped = false;
  source.addEventListener('error', () => {
    if (closed) return;
    dropped = true;
    handlers.state?.('down');
  });
  source.addEventListener('open', () => {
    if (closed) return;
    handlers.state?.('open');
    if (dropped) handlers.reconnected?.();
    dropped = false;
  });
  return close;
}

// The tabs of one browser (N1b fix round, S5): under HTTP/1.1 a browser opens at most six connections per host, so one stream per tab would
// take them all. One tab (the holder of a Web Lock per account) keeps the stream and passes its events to the other tabs over a
// BroadcastChannel; when it closes, the lock passes to the next tab, which opens the stream. Without either API every tab has its own.
export interface ChannelLike {
  postMessage: (message: unknown) => void;
  addEventListener: (type: 'message', listener: (event: MessageEvent<unknown>) => void) => void;
  close: () => void;
}

export interface TabEnvironment {
  lock: ((name: string, signal: AbortSignal, held: () => Promise<void>) => Promise<unknown>) | null;
  channel: ((name: string) => ChannelLike) | null;
}

type Relayed =
  | { type: 'count'; counts: UnreadCount }
  | { type: 'notification'; row: { id: string; kind: NotificationKind } }
  | { type: 'live'; event: LiveEvent }
  | { type: 'reconnected' }
  | { type: 'state'; state: StreamState };

function browserTabs(): TabEnvironment {
  const locks = typeof navigator !== 'undefined' ? navigator.locks : undefined;
  return {
    lock: locks ? (name, signal, held) => locks.request(name, { signal }, held) : null,
    channel: typeof BroadcastChannel === 'undefined' ? null : (name) => new BroadcastChannel(name),
  };
}

export function openSharedLiveStream(
  accountId: string,
  handlers: LiveHandlers,
  create?: (url: string) => EventSourceLike | null,
  tabs: TabEnvironment = browserTabs(),
): () => void {
  if (!tabs.lock || !tabs.channel) return openLiveStream(handlers, create);
  const name = `ipath-live-${accountId}`;
  const channel = tabs.channel(name);
  const stop = new AbortController();
  let closeSource: (() => void) | null = null;
  let release: (() => void) | null = null;
  // Another tab held the stream before this one: when the lock passes to this tab, the events in between were missed.
  let sawHolder = false;
  channel.addEventListener('message', (event) => {
    const message = event.data as Relayed;
    sawHolder = true;
    if (message?.type === 'count') handlers.count(message.counts);
    else if (message?.type === 'notification') handlers.notification(message.row);
    else if (message?.type === 'live') handlers.live?.(message.event);
    else if (message?.type === 'reconnected') handlers.reconnected?.();
    else if (message?.type === 'state') handlers.state?.(message.state);
  });
  void tabs.lock(name, stop.signal, () => new Promise<void>((resolve) => {
    if (stop.signal.aborted) {
      resolve();
      return;
    }

    release = resolve;
    closeSource = openLiveStream({
      count: (counts) => {
        handlers.count(counts);
        channel.postMessage({ type: 'count', counts } satisfies Relayed);
      },
      notification: (row) => {
        handlers.notification(row);
        channel.postMessage({ type: 'notification', row } satisfies Relayed);
      },
      live: (event) => {
        handlers.live?.(event);
        channel.postMessage({ type: 'live', event } satisfies Relayed);
      },
      reconnected: () => {
        handlers.reconnected?.();
        channel.postMessage({ type: 'reconnected' } satisfies Relayed);
      },
      state: (state) => {
        handlers.state?.(state);
        channel.postMessage({ type: 'state', state } satisfies Relayed);
      },
    }, create);
    if (sawHolder) handlers.reconnected?.();
  })).catch(() => {
    // Aborted before this tab got the lock: nothing was opened.
  });

  return () => {
    stop.abort();
    closeSource?.();
    release?.();
    channel.close();
  };
}
