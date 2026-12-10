// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, RouterView } from 'vue-router';
import en from '../../src/locales/en.json';
import { watch } from 'vue';
import { chatOpenAtStart, parseChat, useChat } from '../../src/rooms/useChat';

// ROOMCHAT1: the room's chat drawer and the badge on its toolbar button. The room is a fake; its stream's "chat" events are fed through the hook
// the page hands to useRoom.
const snapshot = ref<Record<string, unknown> | null>(null);
const you = ref<unknown>(null);
const sendChat = vi.fn();
let hooks: { onChat?: (data: string) => void; onOpen?: () => void } = {};

vi.mock('../../src/rooms/useRoom', () => ({
  useRoom: (_id: string, h: typeof hooks) => {
    hooks = h;
    return {
      state: ref({ phase: 'live', snapshot: null, reason: null }), snapshot, you, caseView: ref(null), candidates: ref([]), reconnecting: ref(false),
      open: vi.fn(), selectImage: vi.fn(), sendView: vi.fn(), sendPointer: vi.fn(), leave: vi.fn(), take: vi.fn(), handOver: vi.fn(), switchTo: vi.fn(), endRoom: vi.fn(), invite: vi.fn(),
    };
  },
}));
vi.mock('../../src/rooms/useAudio', () => ({ useAudio: () => ({ notice: ref(null), active: ref(false), busy: ref(false), full: ref(false), onSignal: vi.fn(), onSnapshot: vi.fn(), stop: vi.fn(), dismiss: vi.fn(), join: vi.fn(), leave: vi.fn() }) }));
vi.mock('../../src/api/rooms', () => ({ switchRoomAudio: vi.fn(), sendRoomChat: (...args: unknown[]) => sendChat(...args) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: ref(null) }) }));
vi.mock('../../src/components/SlideViewer.vue', () => ({ default: { render: () => null } }));

const { default: RoomPage } = await import('../../src/pages/RoomPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
async function open() {
  snapshot.value = {
    roomId: 'r1', version: 1, caseId: 'c1', imageId: null, viewport: null, pointer: null, presentationEnded: false, ownerPresent: true, timeoutMinutes: 30,
    participants: [], audioAvailable: false, audioFull: false, audioOn: false,
  };
  you.value = { memberId: 'me', isOwner: false, isPresenter: false, isGuest: true };
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/room/:roomId', component: RoomPage }, { path: '/:rest(.*)', component: { render: () => null } }] });
  await router.push('/room/r1');
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(RouterView) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } })).use(router).mount(root);
  mounted.push({ app, root });
  await router.isReady();
  await nextTick();
  return root;
}
const q = <T extends HTMLElement = HTMLElement>(root: HTMLElement, id: string) => root.querySelector<T>(`[data-testid="${id}"]`);
let n = 0;
async function arrive(memberId: string, text: string, name: string | null = 'Dr. Example', replay = false, id = `msg-${++n}`) {
  hooks.onChat?.(JSON.stringify({ id, memberId, name, guestNo: name ? null : 2, text, sentAt: '2026-12-10T10:00:00Z', replay }));
  await nextTick();
}
async function click(el: HTMLElement | null) {
  el!.click();
  await nextTick();
}

beforeEach(() => window.localStorage.clear());
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  sendChat.mockReset();
});

describe('the chat drawer', () => {
  it('opensByDefault_onADesktop_closesAndOpens_andTheStateIsRemembered', async () => {
    let root = await open();
    expect(q(root, 'room-chat')).not.toBeNull();
    expect(q(root, 'room-chat')!.textContent).toContain('Not saved: gone when the room ends.');
    await click(q(root, 'room-chat-close'));
    expect(q(root, 'room-chat')).toBeNull();
    expect(q(root, 'room-chat-toggle')!.getAttribute('aria-expanded')).toBe('false');

    root = await open();
    expect(q(root, 'room-chat')).toBeNull();
    await click(q(root, 'room-chat-toggle'));
    expect(q(root, 'room-chat')).not.toBeNull();
    expect(window.localStorage.getItem('ipath.room.chatOpen')).toBe('1');
  });

  it('startsClosed_onAPhone_whateverWasRemembered', () => {
    const store = { getItem: () => '1', setItem: vi.fn() };
    expect(chatOpenAtStart(store, true)).toBe(false);
    expect(chatOpenAtStart(store, false)).toBe(true);
    expect(chatOpenAtStart({ getItem: () => '0', setItem: vi.fn() }, false)).toBe(false);
    expect(chatOpenAtStart(null, false)).toBe(true);
  });

  it('showsHtmlAsText_keepsLineBreaks_andNamesAGuestAsTheRoomDoes', async () => {
    const root = await open();
    await arrive('other', '<img src=x onerror=alert(1)><b>bold</b>\nnext line');
    await arrive('guest', 'hi', null);
    const texts = root.querySelectorAll('[data-testid="room-chat-text"]');
    expect(texts[0]!.textContent).toBe('<img src=x onerror=alert(1)><b>bold</b>\nnext line');
    expect(texts[0]!.querySelector('img, b')).toBeNull();
    const messages = root.querySelectorAll('[data-testid="room-chat-message"]');
    expect(messages[0]!.textContent).toContain('Dr. Example');
    expect(messages[1]!.textContent).toContain('Guest 2');
  });

  it('theInput_entersSends_shiftEnterDoesNot_theLimitShowsNearTheEnd', async () => {
    sendChat.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await open();
    const input = q<HTMLTextAreaElement>(root, 'room-chat-input')!;
    expect(input.maxLength).toBe(1000);

    input.value = 'hello';
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', shiftKey: true }));
    await nextTick();
    expect(sendChat).not.toHaveBeenCalled();
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    await vi.waitFor(() => expect(sendChat).toHaveBeenCalledWith('r1', 'hello'));
    await vi.waitFor(() => expect(input.value).toBe(''));

    expect(q(root, 'room-chat-left')).toBeNull();
    input.value = 'a'.repeat(950);
    input.dispatchEvent(new Event('input'));
    await nextTick();
    expect(q(root, 'room-chat-left')!.textContent).toBe('50 characters left');
  });

  it('aRefusedSend_keepsTheText_andSaysWhy', async () => {
    sendChat.mockResolvedValue({ ok: false, status: 429, code: 'Room.ChatRateLimited', errors: {} });
    const root = await open();
    const input = q<HTMLTextAreaElement>(root, 'room-chat-input')!;
    input.value = 'again';
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    await vi.waitFor(() => expect(q(root, 'room-chat-error')?.textContent).toBe('Too many messages. Wait a few seconds.'));
    expect(input.value).toBe('again');
  });
});

describe('the badge', () => {
  it('countsOthersMessages_whileClosed_notMyOwn_andClearsOnOpen', async () => {
    window.localStorage.setItem('ipath.room.chatOpen', '0');
    const root = await open();
    const toggle = q(root, 'room-chat-toggle')!;
    expect(q(root, 'room-chat-badge')).toBeNull();

    await arrive('other', 'one');
    await arrive('me', 'my own');
    await arrive('other', 'two');
    expect(q(root, 'room-chat-badge')!.textContent).toBe('2');
    expect(toggle.getAttribute('aria-label')).toBe('Chat, 2 unread messages');

    // The same message again (a new stream replays the room's chat) does not count twice.
    hooks.onChat?.(JSON.stringify({ id: `msg-${n}`, memberId: 'other', name: 'X', guestNo: null, text: 'two', sentAt: '2026-12-10T10:00:00Z' }));
    await nextTick();
    expect(q(root, 'room-chat-badge')!.textContent).toBe('2');

    await click(toggle);
    expect(q(root, 'room-chat-badge')).toBeNull();
    expect(root.querySelectorAll('[data-testid="room-chat-message"]')).toHaveLength(3);
    await arrive('other', 'while open');
    expect(q(root, 'room-chat-badge')).toBeNull();
  });

  it('parseChat_refusesWhatIsNotAMessage', () => {
    expect(parseChat('not json')).toBeNull();
    expect(parseChat('{"id":"a"}')).toBeNull();
    expect(parseChat('{"id":"a","memberId":"m","text":"t","sentAt":"s"}')?.name).toBeNull();
  });
});

describe('review fixes', () => {
  it('lastId_changesWithEveryMessage_alsoAtTheCapOf200', () => {
    const chat = useChat('r1', () => 'me', null, false);
    let fired = 0;
    watch(chat.lastId, () => { fired++; }, { flush: 'sync' });
    for (let i = 0; i < 205; i++) chat.onChat(JSON.stringify({ id: `cap-${i}`, memberId: 'other', name: 'X', guestNo: null, text: `m${i}`, sentAt: 's', replay: false }));
    expect(chat.messages.value).toHaveLength(200);
    expect(fired).toBe(205);
    expect(chat.lastId.value).toBe('cap-204');
  });

  it('replay_onTheFirstStream_isNotUnread_afterAReconnect_missedMessagesAre', async () => {
    window.localStorage.setItem('ipath.room.chatOpen', '0');
    const root = await open();
    hooks.onOpen?.();
    await arrive('other', 'history one', 'X', true, 'h1');
    await arrive('other', 'history two', 'X', true, 'h2');
    expect(q(root, 'room-chat-badge')).toBeNull();
    await arrive('other', 'live');
    expect(q(root, 'room-chat-badge')!.textContent).toBe('1');

    hooks.onOpen?.();
    await arrive('other', 'history one', 'X', true, 'h1');
    await arrive('other', 'missed while away', 'X', true, 'h3');
    expect(q(root, 'room-chat-badge')!.textContent).toBe('2');
  });

  it('theLiveRegion_saysOnlyOthersLiveMessages_notTheReplay_notMyOwn', async () => {
    const root = await open();
    hooks.onOpen?.();
    expect(q(root, 'room-chat-list')!.getAttribute('aria-live')).toBeNull();
    await arrive('other', 'old', 'X', true);
    expect(q(root, 'room-chat-live')!.textContent).toBe('');
    await arrive('other', 'new one', 'X');
    await arrive('me', 'mine', 'Me');
    expect(q(root, 'room-chat-live')!.textContent).toBe('X: new one');
  });

  it('closeAndEscape_closeTheDrawer_focusTheChatIcon_andEscapeGoesNoFurther', async () => {
    const root = await open();
    await click(q(root, 'room-chat-close'));
    await nextTick();
    expect(document.activeElement).toBe(q(root, 'room-chat-toggle'));

    await click(q(root, 'room-chat-toggle'));
    const outer = vi.fn();
    document.addEventListener('keydown', outer);
    q(root, 'room-chat-input')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await nextTick();
    await nextTick();
    document.removeEventListener('keydown', outer);
    expect(q(root, 'room-chat')).toBeNull();
    expect(outer).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(q(root, 'room-chat-toggle'));
  });

  it('enterWhileSending_isIgnoredQuietly_andTextTypedMeanwhileStays', async () => {
    let finish: (v: unknown) => void = () => {};
    sendChat.mockReturnValue(new Promise((resolve) => { finish = resolve; }));
    const root = await open();
    const input = q<HTMLTextAreaElement>(root, 'room-chat-input')!;
    input.value = 'first';
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    await nextTick();
    input.value = 'first and more';
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    await nextTick();
    expect(sendChat).toHaveBeenCalledTimes(1);
    expect(q(root, 'room-chat-error')).toBeNull();

    finish({ ok: true, status: 204, data: undefined });
    await vi.waitFor(() => expect(input.value).toBe(' and more'));
    expect(q(root, 'room-chat-error')).toBeNull();
  });
});
