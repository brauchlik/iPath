import { watch, type Ref } from 'vue';
import type { NotificationKind, UnreadCount } from '@ui/api/types';
import { handleLiveEvent, handleLiveReconnect, refreshSnapshot, setStreamState } from '@ui/content/liveUpdates';
import { streamPath, type StreamState } from '@ui/notifications/liveStream';
import type { Lifecycle } from '../platform/types';
import type { ConnectionKind } from '../session/connection';
import { showBanner } from './banner';
import { FetchEventStream } from './fetchStream';
import { createLiveConnection } from './liveConnection';

// Glue: the stream runs while the app is paired, in front and its server answered; the shared live-event logic (refetch the counts, tell the
// lists about new cases) does the rest. The numbers are always fetched from the server, never adjusted here.
export interface LiveHooks {
  // A live event names a case (only ids come over the stream): the offline copy fetches that case.
  onCase?: (kind: 'case-posted' | 'comment-posted', caseId: string) => void;
  // A counts-reset (memberships changed, or only the read state: mark-read raises it too): the copy takes over (group list fetched, stored and synced only when it changed,
  // debounced and rate-limited) and returns true; false when it cannot (not open, locked), and the shared live logic refetches the numbers as the web does.
  onCountsReset?: () => boolean;
  // The stream came back after a gap (nothing replays): a full sync.
  onReconnect?: () => void;
  // The bell's own events (MOB8): the unread counts, and a new row (id and kind only; never content).
  onCount?: (counts: UnreadCount) => void;
  onNotification?: (row: { id: string; kind: NotificationKind }) => void;
  onStreamState?: (state: StreamState) => void;
}

export function createLiveService(kind: Ref<ConnectionKind>, lifecycle: Lifecycle, recheck: () => void, hooks: LiveHooks = {}) {
  const connection = createLiveConnection({
    connect: () => new FetchEventStream(streamPath),
    handlers: {
      count: (counts) => hooks.onCount?.(counts),
      notification: (row) => hooks.onNotification?.(row),
      live: (event) => {
        if (event.type !== 'counts-reset' || !hooks.onCountsReset?.()) handleLiveEvent(event);
        showBanner(event);
        if (event.type === 'case-posted' || event.type === 'comment-posted') hooks.onCase?.(event.type, event.caseId);
      },
      reconnected: () => {
        handleLiveReconnect();
        hooks.onReconnect?.();
      },
      state: (state) => {
        setStreamState(state);
        hooks.onStreamState?.(state);
      },
    },
    poll: () => void refreshSnapshot(),
  });

  let inFront = typeof document === 'undefined' || document.visibilityState !== 'hidden';

  function apply() {
    if (inFront && kind.value === 'ready') connection.start();
    else connection.stop();
  }

  watch(kind, apply);
  lifecycle.onActiveChange((active) => {
    inFront = active;
    apply();
    // Back in front: the server may have removed the device or raised the minimum version meanwhile.
    if (active && kind.value === 'ready') recheck();
  });
  apply();

  return { stop: () => connection.stop(), state: () => connection.state };
}
