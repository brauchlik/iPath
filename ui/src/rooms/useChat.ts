import { computed, ref } from 'vue';
import { sendRoomChat, type RoomChatMessage } from '../api/rooms';
import type { NoteStore } from './roomToolbar';

// ROOMCHAT1: the room's chat on one page. Messages come from the room stream ("chat" events; a new stream replays the room's last 200, so
// they are kept once by id). The drawer's open state is remembered per browser; on a phone it always starts closed (there it covers the
// screen). The badge counts messages of others that arrived while the drawer was closed; opening it clears the count. The history the page's
// first stream starts with (replay) is not unread; after a reconnect the replay is counted, so messages missed while away show (each once).
// `announced`: the newest message of someone else that arrived live, for the drawer's screen-reader live region (never a replay). Plain text only.
export const chatMaxChars = 1000;
export const chatKeep = 200;
const openKey = 'ipath.room.chatOpen';

export function parseChat(data: string): RoomChatMessage | null {
  try {
    const m = JSON.parse(data) as Partial<RoomChatMessage>;
    return typeof m.id === 'string' && typeof m.memberId === 'string' && typeof m.text === 'string' && typeof m.sentAt === 'string'
      ? { id: m.id, memberId: m.memberId, name: m.name ?? null, guestNo: m.guestNo ?? null, text: m.text, sentAt: m.sentAt, replay: m.replay === true }
      : null;
  } catch {
    return null;
  }
}

export function chatOpenAtStart(store: NoteStore | null, narrow: boolean): boolean {
  if (narrow) return false;
  try {
    return store?.getItem(openKey) !== '0';
  } catch {
    return true;
  }
}

function rememberChatOpen(store: NoteStore | null, open: boolean) {
  try {
    store?.setItem(openKey, open ? '1' : '0');
  } catch {
    // Blocked storage: the drawer simply starts in its default state next time.
  }
}

export function isNarrowScreen(): boolean {
  try {
    return window.matchMedia('(max-width: 700px), (max-height: 500px)').matches;
  } catch {
    return false;
  }
}

export type ChatSendResult = 'ok' | 'rate' | 'failed';

export function useChat(roomId: string, myMemberId: () => string | undefined, store: NoteStore | null, narrow: boolean) {
  const messages = ref<RoomChatMessage[]>([]);
  const open = ref(chatOpenAtStart(store, narrow));
  const unread = ref(0);
  const sending = ref(false);
  const announced = ref<RoomChatMessage | null>(null);
  // The newest message's id: it changes with every new message, also once the list is at its cap (the length then stays the same).
  const lastId = computed(() => messages.value[messages.value.length - 1]?.id ?? null);
  let streams = 0;

  function onStreamOpen() {
    streams++;
  }

  function onChat(data: string) {
    const message = parseChat(data);
    if (!message || messages.value.some((m) => m.id === message.id)) return;
    messages.value = [...messages.value, message].slice(-chatKeep);
    if (message.memberId === myMemberId()) return;
    if (!message.replay) announced.value = message;
    if (!open.value && !(message.replay && streams <= 1)) unread.value++;
  }

  function setOpen(value: boolean) {
    open.value = value;
    if (value) unread.value = 0;
    rememberChatOpen(store, value);
  }

  async function send(text: string): Promise<ChatSendResult> {
    if (sending.value) return 'failed';
    sending.value = true;
    try {
      const result = await sendRoomChat(roomId, text);
      if (result.ok) return 'ok';
      return result.status === 429 ? 'rate' : 'failed';
    } finally {
      sending.value = false;
    }
  }

  return { messages, lastId, open, unread, sending, announced, onChat, onStreamOpen, setOpen, toggle: () => setOpen(!open.value), send };
}
