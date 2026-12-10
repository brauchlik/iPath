import { computed, onBeforeUnmount, ref } from 'vue';
import {
  closeRoom, handOverPresenter, inviteToRoom, leaveRoom, roomCandidates, roomCaseView, roomStreamPath, switchRoomCase, syncRoom, takePresenter,
  type RoomCandidate, type RoomCaseView, type RoomPointer, type RoomSnapshot, type RoomViewport,
} from '../api/rooms';
import { applyEnd, applySnapshot, createSyncSender, initialRoomState, parseSnapshot } from './roomState';

// One room on one page (CR1): the stream, the case the room shows, and the actions the role allows. The server decides every role; the
// page only hides what would be refused.
// AUDIO1: the room's audio gets what the stream carries for it: signalling messages ("signal" events, each its own, in order) and the snapshots it accepted.
export interface RoomHooks {
  onSignal?: (data: string) => void;
  onSnapshot?: (snapshot: RoomSnapshot) => void;
  // ROOMCHAT1: a chat message of the room ("chat" events; a new stream replays the room's last messages).
  onChat?: (data: string) => void;
  // ROOMCHAT1: the stream (re)connected; the chat counts a replay as unread only after a reconnect.
  onOpen?: () => void;
}

export function useRoom(roomId: string, hooks: RoomHooks = {}) {
  const state = ref(initialRoomState());
  const caseView = ref<RoomCaseView | null>(null);
  const candidates = ref<RoomCandidate[]>([]);
  const failed = ref<number | null>(null);
  const reconnecting = ref(false);
  let source: EventSource | null = null;
  let shownCase: string | null = null;
  let poll: ReturnType<typeof setInterval> | null = null;

  const snapshot = computed(() => state.value.snapshot);
  const you = computed(() => snapshot.value?.you ?? null);

  const sender = createSyncSender(async (body) => {
    const result = await syncRoom(roomId, body);
    return result.ok ? 204 : result.status;
  });

  async function refreshCase() {
    const result = await roomCaseView(roomId);
    if (result.ok) caseView.value = result.data;
    else if (result.status === 404) caseView.value = null;
  }

  async function refreshCandidates() {
    if (!you.value?.isOwner) return;
    const result = await roomCandidates(roomId);
    if (result.ok) candidates.value = result.data;
  }

  function onSnapshot(data: string) {
    const parsed = parseSnapshot(data);
    if (!parsed) return;
    reconnecting.value = false;
    state.value = applySnapshot(state.value, parsed);
    if (state.value.snapshot === parsed) hooks.onSnapshot?.(parsed);
    if (parsed.caseId !== shownCase) {
      shownCase = parsed.caseId;
      if (parsed.caseId) void refreshCase();
      else caseView.value = null;
      void refreshCandidates();
    }
  }

  function close() {
    source?.close();
    source = null;
    if (poll) clearInterval(poll);
    poll = null;
    sender.cancel();
    reconnecting.value = false;
  }

  function open() {
    source = new EventSource(roomStreamPath(roomId));
    source.addEventListener('snapshot', (e) => onSnapshot((e as MessageEvent<string>).data));
    source.addEventListener('signal', (e) => hooks.onSignal?.((e as MessageEvent<string>).data));
    source.addEventListener('chat', (e) => hooks.onChat?.((e as MessageEvent<string>).data));
    for (const name of ['closed', 'left'] as const) {
      source.addEventListener(name, (e) => {
        const before = state.value;
        state.value = applyEnd(state.value, name, (e as MessageEvent<string>).data);
        if (state.value.phase === 'closed' || state.value.phase === 'left' || state.value === before) close();
      });
    }

    // A dropped connection is retried by the browser; one refused outright (404: no longer a member) is the end of this member's part.
    source.addEventListener('open', () => {
      reconnecting.value = false;
      hooks.onOpen?.();
    });
    source.addEventListener('error', () => {
      reconnecting.value = source?.readyState === EventSource.CONNECTING;
      if (source?.readyState === EventSource.CLOSED && state.value.phase !== 'closed') {
        state.value = { ...state.value, phase: 'left', reason: state.value.reason ?? 'removed' };
        close();
      }
    });
    // Comments are read, not streamed: the view is fetched again now and then (a blind case still answers none).
    poll = setInterval(() => { if (shownCase) void refreshCase(); }, 20_000);
  }

  const run = async (call: () => Promise<{ ok: boolean; status: number }>) => {
    const result = await call();
    failed.value = result.ok ? null : result.status;
    return result.ok;
  };

  onBeforeUnmount(close);

  return {
    state, snapshot, you, caseView, candidates, failed, reconnecting,
    open, close,
    sendView: (viewport: RoomViewport) => sender.push({ viewport }),
    sendPointer: (pointer: RoomPointer) => sender.push({ pointer }),
    selectImage: (imageId: string) => sender.push({ imageId }),
    take: () => run(() => takePresenter(roomId)),
    handOver: (to: string) => run(() => handOverPresenter(roomId, to)),
    switchTo: (caseId: string) => run(() => switchRoomCase(roomId, caseId)),
    endRoom: async () => { const ok = await run(() => closeRoom(roomId)); return ok; },
    leave: async () => { const ok = await run(() => leaveRoom(roomId)); close(); return ok; },
    invite: async () => { const result = await inviteToRoom(roomId); failed.value = result.ok ? null : result.status; return result.ok ? result.data : null; },
  };
}
