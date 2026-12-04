import type { RoomImage, RoomSnapshot, RoomSyncBody, RoomViewport } from '../api/rooms';
import { browserCanShow } from '../content/gallery';
import type { SlideSource } from '../content/slideSource';

// The client side of a room (CR1): what the stream says, how it ends, how the presenter's moves are sent, and where the room's files are.
export type RoomPhase = 'joining' | 'live' | 'ended' | 'closed' | 'left';

export interface RoomClientState {
  phase: RoomPhase;
  snapshot: RoomSnapshot | null;
  // why the room or the member's part in it ended ("expired", "ownerGone", "empty", "removed", ...), for the message
  reason: string | null;
}

export const initialRoomState = (): RoomClientState => ({ phase: 'joining', snapshot: null, reason: null });

// A snapshot older than the one held is dropped (a late event); the first one makes the room live. "presentationEnded" is a state of a
// live room: the room stays, nothing is presented.
export function applySnapshot(state: RoomClientState, snapshot: RoomSnapshot): RoomClientState {
  if (state.phase === 'closed' || state.phase === 'left') return state;
  if (state.snapshot && snapshot.roomId === state.snapshot.roomId && snapshot.version < state.snapshot.version) return state;
  return { phase: snapshot.presentationEnded ? 'ended' : 'live', snapshot, reason: null };
}

// "closed": the room ended for everyone. "left": this member's part ended (left, removed, banned, signed out); "replaced" is a newer
// stream of the same member taking this one's place, which changes nothing here.
export function applyEnd(state: RoomClientState, event: 'closed' | 'left', data: string): RoomClientState {
  let reason: string | null = null;
  try {
    const parsed = JSON.parse(data) as { reason?: unknown };
    reason = typeof parsed.reason === 'string' ? parsed.reason : null;
  } catch {
    reason = null;
  }

  if (event === 'left' && reason === 'replaced') return state;
  return { ...state, phase: event, reason };
}

export function parseSnapshot(data: string): RoomSnapshot | null {
  try {
    const value = JSON.parse(data) as RoomSnapshot;
    return typeof value?.roomId === 'string' && typeof value.version === 'number' && Array.isArray(value.participants) ? value : null;
  } catch {
    return null;
  }
}

// The shared view in the units the room shares: the centre in the viewport's own coordinates (the image is 1 wide) and the zoom
// relative to the "fit" zoom, so windows of different sizes show the same part of the image.
export const sameView = (a: RoomViewport | null, b: RoomViewport | null): boolean =>
  a === b || (a !== null && b !== null && Math.abs(a.x - b.x) < 1e-4 && Math.abs(a.y - b.y) < 1e-4 && Math.abs(a.zoom - b.zoom) < 1e-3);

// The files of the presented case are read through the room's own routes: the room's id in the path, the member's session as the
// cookie. Never the case's own addresses.
export function roomSlideSource(roomId: string, image: RoomImage): SlideSource | null {
  const base = `/api/rooms/${encodeURIComponent(roomId)}/media`;
  const file = encodeURIComponent(image.id);
  if (!image.available) return null;
  switch (image.mode) {
    case 'image':
      return { kind: 'image', url: browserCanShow(image.contentType) ? `${base}/images/${file}` : `${base}/images/${file}/thumbnails/large` };
    case 'dzi':
      return { kind: 'dzi', url: `${base}/files/${file}/dzi` };
    default:
      return { kind: 'image', url: `${base}/images/${file}/thumbnails/large` };
  }
}

export const roomThumbnailUrl = (roomId: string, imageId: string): string =>
  `/api/rooms/${encodeURIComponent(roomId)}/media/images/${encodeURIComponent(imageId)}/thumbnails/small`;

// Sending the presenter's moves (viewport, pointer, image): at most one request in flight and one every `interval` ms; moves that come
// meanwhile are merged into the next one (the latest value of each part wins), so a hand on the mouse wheel costs a few requests.
// A 429 waits one interval longer and sends the merged rest. send answers the HTTP status (0: no answer).
export interface SyncTimers {
  now: () => number;
  setTimer: (run: () => void, ms: number) => unknown;
  clearTimer: (handle: unknown) => void;
}

export const browserTimers: SyncTimers = {
  now: () => Date.now(),
  setTimer: (run, ms) => setTimeout(run, ms),
  clearTimer: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
};

export function createSyncSender(send: (body: RoomSyncBody) => Promise<number>, interval = 100, timers: SyncTimers = browserTimers) {
  let pending: RoomSyncBody | null = null;
  let timer: unknown = null;
  let sending = false;
  let last = Number.NEGATIVE_INFINITY;
  let extra = 0;

  const schedule = () => {
    if (timer !== null || sending) return;
    const wait = Math.max(0, last + interval + extra - timers.now());
    timer = timers.setTimer(() => void flush(), wait);
  };

  const flush = async () => {
    timer = null;
    if (sending || pending === null) return;
    const body = pending;
    pending = null;
    sending = true;
    last = timers.now();
    const status = await send(body);
    sending = false;
    extra = status === 429 ? interval : 0;
    if (pending !== null) schedule();
  };

  return {
    push(body: RoomSyncBody) {
      pending = { ...pending, ...body };
      schedule();
    },
    cancel() {
      if (timer !== null) timers.clearTimer(timer);
      timer = null;
      pending = null;
    },
  };
}
