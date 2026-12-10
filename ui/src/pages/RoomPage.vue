<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { isTypingTarget } from '../content/browse';
import { caseDisplayTitle } from '../content/caseSummary';
import { useRoute, useRouter } from 'vue-router';
import { switchRoomAudio, type RoomChatMessage, type RoomParticipant } from '../api/rooms';
import ImageUnavailable from '../components/ImageUnavailable.vue';
import SlideViewer from '../components/SlideViewer.vue';
import RoomIcon from '../rooms/RoomIcon.vue';
import { roomSlideSource, roomThumbnailUrl, sameView } from '../rooms/roomState';
import { audioButtonState, browserNoteStore, neighbourImage, panelStillValid, rememberShareNote, roomBand, shareNoteSeen, toolbarFlags, togglePanel, type RoomPanel } from '../rooms/roomToolbar';
import { useAudio } from '../rooms/useAudio';
import { chatMaxChars, isNarrowScreen, useChat } from '../rooms/useChat';
import { useRoom, type RoomHooks } from '../rooms/useRoom';
import { useSession } from '../session/useSession';

// The case room (CR1, laid out in CR2 like a slide show): no page frame, the image fills the screen, one toolbar line. Members, the case
// switch and the comments open as panels (bottom sheets on the phone). Everything shown here comes through the room's own routes; the page
// has no menu, list or link to anything else, so a guest has nowhere to go. All text is plain (no v-html).
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const { me } = useSession();
const roomId = String(route.params.roomId);
// AUDIO1: the room's audio takes the stream's signalling messages and snapshots through these hooks (set once the audio exists, which needs the room's snapshot).
const hooks: RoomHooks = {};
const room = useRoom(roomId, hooks);
const { state, snapshot, you, caseView, candidates, reconnecting } = room;
const audio = useAudio(roomId, snapshot);
hooks.onSignal = audio.onSignal;
hooks.onSnapshot = audio.onSnapshot;
// ROOMCHAT1: the room's chat (a drawer on the right, a sheet over the screen on a phone); the text is shown as plain text only.
const chat = useChat(roomId, () => you.value?.memberId, browserNoteStore(), isNarrowScreen());
hooks.onChat = chat.onChat;
hooks.onOpen = chat.onStreamOpen;

const viewerRef = ref<InstanceType<typeof SlideViewer> | null>(null);
const copied = ref(false);
const inviteShown = ref(false);
const leaving = ref(false);
const closing = ref(false);
const panel = ref<RoomPanel | null>(null);
const noteOpen = ref(!shareNoteSeen(browserNoteStore()));
const popover = ref<HTMLElement | null>(null);
const confirmCard = ref<HTMLElement | null>(null);
let opener: HTMLElement | null = null;
let confirmOpener: HTMLElement | null = null;

const isPresenter = computed(() => you.value?.isPresenter === true);
const pointerOn = computed(() => snapshot.value?.pointer?.visible === true);
const others = computed(() => (snapshot.value?.participants ?? []).filter((p) => p.id !== you.value?.memberId));
const comments = computed(() => caseView.value?.comments ?? null);
const flags = computed(() => toolbarFlags({ you: you.value, phase: state.value.phase, candidates: candidates.value.length, comments: comments.value === null ? null : comments.value.length, audioAvailable: snapshot.value?.audioAvailable === true }));
const band = computed(() => roomBand(state.value.phase, snapshot.value?.ownerPresent ?? true, reconnecting.value));
// The case view arrives after the snapshot that names the case: until it is the presented case's, the old one must not be matched.
const loaded = computed(() => caseView.value !== null && caseView.value.caseId === snapshot.value?.caseId);
const image = computed(() => (loaded.value ? caseView.value?.images.find((i) => i.id === snapshot.value?.imageId) ?? null : null));
const source = computed(() => (image.value ? roomSlideSource(roomId, image.value) : null));
const index = computed(() => candidates.value.findIndex((c) => c.id === snapshot.value?.caseId));
const title = computed(() => (loaded.value ? caseView.value?.title : null) || t('shell.room.title'));
const lastShown = ref(snapshot.value?.viewport ?? null);
const panelLabel = computed(() => {
  switch (panel.value) {
    case 'members': return t('shell.room.participants');
    case 'cases': return t('shell.room.switcher');
    case 'comments': return t('shell.room.comments');
    default: return t('shell.room.info');
  }
});

const audioNotice = computed(() => {
  const n = audio.notice.value;
  if (!n) return null;
  switch (n.key) {
    case 'micDenied': return t('shell.room.audio.micDenied');
    case 'noDevice': return t('shell.room.audio.noDevice');
    case 'failed': return t('shell.room.audio.failed');
    case 'full': return t('shell.room.audio.full');
    case 'unavailable': return t('shell.room.audio.unavailable');
    case 'lost': return t('shell.room.audio.lost');
    case 'off': return t('shell.room.audio.off');
    case 'switchedOff': return t('shell.room.audio.switchedOff');
    default: {
      const peer = n.peerId;
      const who = snapshot.value?.participants.find((p) => p.id === peer);
      return t('shell.room.audio.peerFailed', { name: who ? nameOf(who) : t('shell.room.anonymous') });
    }
  }
});
// AUDIO2: my own audio state, shown by shape and text as well as colour; and the owner's voice-room switch.
const audioOn = computed(() => snapshot.value?.audioOn === true);
const audioState = computed(() => audioButtonState({ active: audio.active.value, audioOn: audioOn.value, full: audio.full.value }));
const audioLabel = computed(() => {
  switch (audioState.value) {
    case 'in': return t('shell.room.audio.inLeave');
    case 'off': return t('shell.room.audio.off');
    case 'full': return t('shell.room.audio.full');
    default: return t('shell.room.audio.join');
  }
});
const switching = ref(false);
const switchFailed = ref(false);
const switchTitle = computed(() => (audioOn.value ? t('shell.room.audio.switchOffTitle') : t('shell.room.audio.switchOnTitle')));

async function toggleVoiceRoom() {
  if (switching.value) return;
  switching.value = true;
  switchFailed.value = false;
  try {
    const result = await switchRoomAudio(roomId, !audioOn.value);
    switchFailed.value = !result.ok;
  } finally {
    switching.value = false;
  }
}

const chatText = ref('');
const chatNotice = ref<'rate' | 'failed' | null>(null);
const chatList = ref<HTMLElement | null>(null);
const chatInput = ref<HTMLTextAreaElement | null>(null);
const chatToggle = ref<HTMLElement | null>(null);
let chatPinned = true;
const chatShown = computed(() => flags.value.chat && chat.open.value);
const chatLeft = computed(() => chatMaxChars - chatText.value.length);
const chatToggleLabel = computed(() => {
  if (chat.unread.value > 0) return t('shell.room.chat.unread', { n: chat.unread.value });
  return chat.open.value ? t('shell.room.chat.close') : t('shell.room.chat.open');
});
// The drawer's screen-reader live region says only messages of others that arrive live (never the replayed history).
const chatAnnouncement = computed(() => (chat.announced.value ? `${chatName(chat.announced.value)}: ${chat.announced.value.text}` : ''));
const chatName = (m: RoomChatMessage) => m.name ?? (m.guestNo !== null ? t('shell.room.guestN', { n: m.guestNo }) : t('shell.room.anonymous'));
const chatTime = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });

// Follow the newest message unless the person scrolled up to read.
function onChatScroll() {
  const el = chatList.value;
  if (el) chatPinned = el.scrollHeight - el.scrollTop - el.clientHeight < 24;
}

async function scrollChatDown() {
  await nextTick();
  const el = chatList.value;
  if (el) el.scrollTop = el.scrollHeight;
}

// The newest message's id, not the list's length: at the cap of 200 the length no longer changes.
watch(chat.lastId, () => { if (chatPinned) void scrollChatDown(); });
watch(chatShown, (shown) => {
  if (!shown) return;
  chatPinned = true;
  void scrollChatDown();
});

async function toggleChat() {
  chat.toggle();
  if (chat.open.value) {
    await nextTick();
    chatInput.value?.focus();
  }
}

// Closed by its own button or Escape: the focus goes back to the toolbar's chat icon.
async function closeChat() {
  chat.setOpen(false);
  await nextTick();
  chatToggle.value?.focus();
}

async function sendChat() {
  // Enter again while a message is on its way does nothing (no error); what is typed meanwhile stays.
  if (chat.sending.value) return;
  const raw = chatText.value;
  const text = raw.trim();
  if (!text || text.length > chatMaxChars) return;
  const result = await chat.send(text);
  if (result === 'ok') {
    chatText.value = chatText.value.startsWith(raw) ? chatText.value.slice(raw.length) : chatText.value;
    chatNotice.value = null;
    chatPinned = true;
  } else {
    chatNotice.value = result;
  }
}

// Enter sends, Shift+Enter is a line break (and an input method's Enter is its own).
function onChatKey(event: KeyboardEvent) {
  if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return;
  event.preventDefault();
  void sendChat();
}

const nameOf = (p: RoomParticipant) => p.name ?? (p.guestNo !== null ? t('shell.room.guestN', { n: p.guestNo }) : t('shell.room.anonymous'));

onMounted(() => {
  room.open();
  document.addEventListener('keydown', onKey);
});
onBeforeUnmount(() => document.removeEventListener('keydown', onKey));

// The room ended for everybody or for this member (left, removed, the stream ended for good): the microphone is let go.
watch(() => state.value.phase, (phase) => {
  if (phase === 'closed' || phase === 'left') audio.stop();
});

function toggleAudio() {
  if (audio.active.value) void audio.leave();
  else void audio.join();
}

watch(flags, (now) => {
  if (!panelStillValid(panel.value, now)) panel.value = null;
});

async function show(requested: RoomPanel, event: Event) {
  const opening = togglePanel(panel.value, requested);
  if (opening) opener = event.currentTarget as HTMLElement;
  panel.value = opening;
  if (opening) {
    await nextTick();
    popover.value?.querySelector<HTMLElement>('button:not(:disabled)')?.focus();
  }
}

async function hidePanel() {
  panel.value = null;
  await nextTick();
  opener?.focus();
}

// ← → page the images through the same handler as the thumbnails and the toolbar buttons (as in the focus view); only who may pick an image can.
function onKey(event: KeyboardEvent) {
  if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
    if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey || event.isComposing || isTypingTarget(event.target)) return;
    if (stepImage(event.key === 'ArrowLeft' ? -1 : 1)) event.preventDefault();
    return;
  }

  if (event.key !== 'Escape') return;
  if (leaving.value || closing.value) {
    void cancelConfirm();
  } else if (panel.value) {
    void hidePanel();
  } else if (isPresenter.value && pointerOn.value) {
    hidePointer();
  } else if (chatShown.value) {
    void closeChat();
  }
}

const hidePointer = () => room.sendPointer({ x: 0, y: 0, visible: false });

function togglePointer() {
  if (!isPresenter.value) return;
  const at = viewerRef.value?.centre();
  if (pointerOn.value) hidePointer();
  else if (at) room.sendPointer({ x: at.x, y: at.y, visible: true });
}

function pickImage(id: string) {
  if (id === snapshot.value?.imageId) return;
  if (pointerOn.value) hidePointer();
  room.selectImage(id);
}

const images = computed(() => (loaded.value ? caseView.value?.images ?? [] : []));
const previousImage = computed(() => neighbourImage(images.value, snapshot.value?.imageId, -1));
const nextImage = computed(() => neighbourImage(images.value, snapshot.value?.imageId, 1));

// The toolbar buttons and the arrow keys: the same as a click on the neighbouring thumbnail (which is disabled for everyone but the presenter).
function stepImage(step: -1 | 1): boolean {
  const id = step < 0 ? previousImage.value : nextImage.value;
  if (!isPresenter.value || state.value.phase !== 'live' || !id) return false;
  pickImage(id);
  return true;
}

function onView(view: { x: number; y: number; zoom: number }) {
  if (!isPresenter.value || sameView(view, lastShown.value)) return;
  lastShown.value = view;
  room.sendView(view);
}

function dismissNote() {
  noteOpen.value = false;
  rememberShareNote(browserNoteStore());
}

async function copyInvite() {
  const made = await room.invite();
  if (!made) return;
  inviteShown.value = true;
  try {
    await navigator.clipboard.writeText(made.link);
    copied.value = true;
  } catch {
    copied.value = false;
  }
}

async function askConfirm(which: 'leave' | 'close') {
  confirmOpener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  panel.value = null;
  leaving.value = which === 'leave';
  closing.value = which === 'close';
  await nextTick();
  confirmCard.value?.querySelector<HTMLElement>('button')?.focus();
}

async function cancelConfirm() {
  leaving.value = false;
  closing.value = false;
  await nextTick();
  confirmOpener?.focus();
}

async function leave(confirmed: boolean) {
  const ownerWithOthers = you.value?.isOwner === true && others.value.length > 0;
  if (ownerWithOthers && !confirmed) {
    await askConfirm('leave');
    return;
  }

  audio.stop();
  await room.leave();
  await router.replace(me.value ? '/' : '/login');
}

async function endForAll() {
  await room.endRoom();
  closing.value = false;
}

async function hand(to: string) {
  await room.handOver(to);
  panel.value = null;
}

async function take() {
  await room.take();
  panel.value = null;
}

async function switchTo(id: string) {
  panel.value = null;
  await room.switchTo(id);
}

const switchBy = (step: number) => {
  const next = candidates.value[index.value + step];
  if (next) void room.switchTo(next.id);
};

function dismissInvite() {
  inviteShown.value = false;
  copied.value = false;
}
</script>

<template>
  <div class="roompage" data-testid="room-page">
    <header class="roomtb" data-testid="room-toolbar">
      <div v-if="flags.switcher" class="rtgroup" role="group" :aria-label="t('shell.room.switcher')" data-testid="room-switcher">
        <button type="button" class="rtb rt-wide" :title="t('shell.room.previous')" :aria-label="t('shell.room.previous')" :disabled="index <= 0" data-testid="room-previous" @click="switchBy(-1)">
          <RoomIcon name="previous" />
        </button>
        <button type="button" class="rtb rt-wide" :title="t('shell.room.next')" :aria-label="t('shell.room.next')" :disabled="index === -1 || index >= candidates.length - 1" data-testid="room-next" @click="switchBy(1)">
          <RoomIcon name="next" />
        </button>
        <button type="button" class="rtb" :class="{ on: panel === 'cases' }" :title="t('shell.room.switcher')" :aria-label="t('shell.room.switcher')" :aria-expanded="panel === 'cases'" data-testid="room-cases" @click="show('cases', $event)">
          <RoomIcon name="cases" />
        </button>
      </div>

      <h1 class="rttitle" tabindex="-1" :title="title">{{ title }}</h1>

      <div v-if="state.phase === 'live' && images.length > 1" class="rtgroup rtnav" role="group" :aria-label="t('shell.room.images')" data-testid="room-image-nav">
        <button type="button" class="rtb" :title="`${t('shell.imageView.previous')} (←)`" :aria-label="t('shell.imageView.previous')" :disabled="!isPresenter || !previousImage" data-testid="room-image-previous" @click="stepImage(-1)">
          <RoomIcon name="previous" />
        </button>
        <button type="button" class="rtb" :title="`${t('shell.imageView.next')} (→)`" :aria-label="t('shell.imageView.next')" :disabled="!isPresenter || !nextImage" data-testid="room-image-next" @click="stepImage(1)">
          <RoomIcon name="next" />
        </button>
      </div>

      <div class="rtgroup rtright">
        <button v-if="flags.members" type="button" class="rtb rt-wide" :class="{ on: panel === 'info' }" :title="t('shell.room.info')" :aria-label="t('shell.room.info')" :aria-expanded="panel === 'info'" data-testid="room-info" @click="show('info', $event)">
          <RoomIcon name="info" />
        </button>
        <button v-if="flags.comments" type="button" class="rtb" :class="{ on: panel === 'comments' }" :title="t('shell.room.comments')" :aria-label="t('shell.room.comments')" :aria-expanded="panel === 'comments'" data-testid="room-comments-toggle" @click="show('comments', $event)">
          <RoomIcon name="comments" />
        </button>
        <button v-if="flags.chat" ref="chatToggle" type="button" class="rtb rtchat" :class="{ on: chatShown }" :title="t('shell.room.chat.title')" :aria-label="chatToggleLabel" :aria-expanded="chatShown" aria-controls="room-chat" data-testid="room-chat-toggle" @click="toggleChat">
          <RoomIcon name="chat" /><span v-if="chat.unread.value > 0" class="rtbadge" aria-hidden="true" data-testid="room-chat-badge">{{ chat.unread.value > 99 ? '99+' : chat.unread.value }}</span>
        </button>
        <button v-if="flags.members" type="button" class="rtb rtcounted" :class="{ on: panel === 'members' }" :title="t('shell.room.participants')" :aria-label="t('shell.room.membersCount', { n: snapshot?.participants.length ?? 0 })" :aria-expanded="panel === 'members'" data-testid="room-members" @click="show('members', $event)">
          <RoomIcon name="members" /><span class="rtcount" data-testid="room-count">{{ snapshot?.participants.length ?? 0 }}</span>
        </button>
        <button v-if="flags.audioSwitch" type="button" class="rtb rtswitch" :class="{ swon: audioOn }" role="switch" :aria-checked="audioOn" :title="switchTitle" :aria-label="t('shell.room.audio.voiceRoom')" :disabled="switching" data-testid="room-audio-switch" @click="toggleVoiceRoom">
          <span class="rttrack" aria-hidden="true"><span class="rtknob" /></span>
          <span class="rtswtext" data-testid="room-audio-switch-text">{{ audioOn ? t('shell.room.audio.voiceRoomOn') : t('shell.room.audio.voiceRoomOff') }}</span>
        </button>
        <button v-if="flags.audio" type="button" class="rtb rtaudio" :class="{ live: audioState === 'in' }" :data-state="audioState" :title="audioLabel" :aria-label="audioLabel" :aria-pressed="audio.active.value" :disabled="audio.busy.value || audioState === 'off' || audioState === 'full'" data-testid="room-audio" @click="toggleAudio">
          <span class="rtmic"><RoomIcon name="mic" /><span v-if="audioState === 'in'" class="rtdot" aria-hidden="true" /></span>
          <span v-if="audioState === 'in'" class="rtaudiotext" data-testid="room-audio-chip">{{ t('shell.room.audio.inAudio') }}</span>
          <span v-else-if="audioState === 'off' && !flags.audioSwitch" class="rtaudiotext dim" data-testid="room-audio-chip">{{ t('shell.room.audio.voiceRoomOff') }}</span>
          <span v-else-if="audioState === 'full'" class="rtaudiotext dim" data-testid="room-audio-chip">{{ t('shell.room.audio.full') }}</span>
        </button>
        <button v-if="flags.take && isPresenter" type="button" class="rtb" :class="{ on: pointerOn }" :title="pointerOn ? t('shell.room.pointerHide') : t('shell.room.pointerShow')" :aria-label="pointerOn ? t('shell.room.pointerHide') : t('shell.room.pointerShow')" :aria-pressed="pointerOn" data-testid="room-pointer-toggle" @click="togglePointer">
          <RoomIcon name="pointer" />
        </button>
        <button v-if="flags.take" type="button" class="rtb" :class="{ on: isPresenter }" :title="isPresenter ? t('shell.room.holdPointer') : t('shell.room.take')" :aria-label="isPresenter ? t('shell.room.holdPointer') : t('shell.room.take')" :aria-pressed="isPresenter" data-testid="room-take" @click="isPresenter || take()">
          <RoomIcon name="take" />
        </button>
        <button v-if="flags.invite" type="button" class="rtb" :title="t('shell.room.invite')" :aria-label="t('shell.room.invite')" data-testid="room-invite" @click="copyInvite">
          <RoomIcon name="invite" />
        </button>
        <button v-if="flags.close" type="button" class="rtb" :title="t('shell.room.close')" :aria-label="t('shell.room.close')" data-testid="room-close" @click="askConfirm('close')">
          <RoomIcon name="close" />
        </button>
        <button type="button" class="rtb" :title="t('shell.room.leave')" :aria-label="t('shell.room.leave')" data-testid="room-leave" @click="leave(false)">
          <RoomIcon name="leave" />
        </button>
      </div>
    </header>

    <div class="roombody">
      <main class="roomstage">
        <p v-if="state.phase === 'joining'" class="roomcenter" role="status">{{ t('shell.room.connecting') }}</p>
        <p v-else-if="state.phase === 'closed'" class="roomcenter" role="alert" data-testid="room-closed">{{ t('shell.room.closed') }}</p>
        <p v-else-if="state.phase === 'left'" class="roomcenter" role="alert" data-testid="room-left">{{ t('shell.room.left') }}</p>

        <template v-else-if="snapshot">
          <div v-if="state.phase === 'live'" class="roomview" data-testid="room-viewer">
            <SlideViewer
              v-if="source" ref="viewerRef" :source="source" :label="title" :view="snapshot.viewport" :pointer="snapshot.pointer"
              :reporting="isPresenter" @viewchange="onView" @pointermove="room.sendPointer"
            />
            <p v-else-if="!loaded" class="roomcenter" role="status">{{ t('shell.room.loadingCase') }}</p>
            <div v-else-if="(caseView?.images.length ?? 0) > 0" class="roomcenter" data-testid="room-image-unavailable"><ImageUnavailable /></div>
            <p v-else class="roomcenter" data-testid="room-no-image">{{ t('shell.room.noImage') }}</p>
          </div>

          <ul v-if="state.phase === 'live' && images.length > 1" class="roomstrip" :aria-label="t('shell.room.images')">
            <li v-for="i in images" :key="i.id">
              <button type="button" :disabled="!isPresenter" :aria-pressed="i.id === snapshot.imageId" :title="i.title ?? ''" :aria-label="i.title ?? t('shell.room.images')" @click="pickImage(i.id)">
                <img :src="roomThumbnailUrl(roomId, i.id)" alt="" width="64" height="48">
              </button>
            </li>
          </ul>

          <div class="roombands">
            <p v-if="band === 'reconnecting'" class="roomband bad" role="alert" data-testid="room-reconnecting">{{ t('shell.room.reconnecting') }}</p>
            <p v-else-if="band === 'ended'" class="roomband bad" role="alert" data-testid="room-ended">{{ t('shell.room.ended') }}</p>
            <p v-else-if="band === 'ownerless'" class="roomband" role="status" data-testid="room-ownerless">{{ t('shell.room.ownerless', { minutes: snapshot.timeoutMinutes }) }}</p>
            <p v-if="audioNotice" class="roomband bad" role="alert" data-testid="room-audio-notice">
              <span>{{ audioNotice }}</span>
              <button type="button" class="rtb small" :title="t('shell.room.dismiss')" :aria-label="t('shell.room.dismiss')" @click="audio.dismiss"><RoomIcon name="dismiss" /></button>
            </p>
            <p v-else-if="audio.active.value" class="roomband" role="status" data-testid="room-audio-hint">{{ t('shell.room.audio.hint') }}</p>
            <p v-else-if="flags.audio && !flags.audioSwitch && audioState === 'off'" class="roomband rtnarrowband" role="status" data-testid="room-audio-off-band">{{ t('shell.room.audio.off') }}</p>
            <p v-if="switchFailed" class="roomband bad" role="alert" data-testid="room-audio-switch-failed">
              <span>{{ t('shell.room.audio.switchFailed') }}</span>
              <button type="button" class="rtb small" :title="t('shell.room.dismiss')" :aria-label="t('shell.room.dismiss')" @click="switchFailed = false"><RoomIcon name="dismiss" /></button>
            </p>
            <p v-if="noteOpen && state.phase === 'live'" class="roomband" role="status" data-testid="room-share-note">
              <span>{{ t('shell.room.shareNote') }}</span>
              <button type="button" class="rtb small" :title="t('shell.room.dismiss')" :aria-label="t('shell.room.dismiss')" data-testid="room-note-dismiss" @click="dismissNote"><RoomIcon name="dismiss" /></button>
            </p>
            <p v-if="inviteShown" class="roomband" role="status" data-testid="room-invite-note">
              <span>{{ copied ? `${t('shell.room.copied')} ` : '' }}{{ t('shell.room.inviteNote', { minutes: snapshot.timeoutMinutes }) }}</span>
              <button type="button" class="rtb small" :title="t('shell.room.dismiss')" :aria-label="t('shell.room.dismiss')" @click="dismissInvite"><RoomIcon name="dismiss" /></button>
            </p>
          </div>

          <div v-if="leaving" ref="confirmCard" class="roomconfirm" role="alertdialog" aria-modal="false" :aria-label="t('shell.room.leave')" data-testid="room-leave-warning">
            <p>{{ t('shell.room.leaveWarning', { minutes: snapshot.timeoutMinutes }) }}</p>
            <div class="roomconfirmbtns">
              <button type="button" class="btn" @click="cancelConfirm">{{ t('shell.room.stay') }}</button>
              <button type="button" class="btn danger" data-testid="room-leave-confirm" @click="leave(true)">{{ t('shell.room.leaveConfirm') }}</button>
            </div>
          </div>

          <div v-if="closing" ref="confirmCard" class="roomconfirm" role="alertdialog" aria-modal="false" :aria-label="t('shell.room.close')" data-testid="room-close-warning">
            <p>{{ t('shell.room.closeWarning') }}</p>
            <div class="roomconfirmbtns">
              <button type="button" class="btn" @click="cancelConfirm">{{ t('shell.room.stay') }}</button>
              <button type="button" class="btn danger" data-testid="room-close-confirm" @click="endForAll">{{ t('shell.room.closeConfirm') }}</button>
            </div>
          </div>

          <template v-if="panel">
            <div class="roomscrim" @click="hidePanel" />
            <section ref="popover" class="roompop" :class="`pop-${panel}`" role="dialog" aria-modal="false" :aria-label="panelLabel">
              <template v-if="panel === 'members'">
                <ul class="roomppl" data-testid="room-participants">
                  <li v-for="p in snapshot.participants" :key="p.id">
                    <span class="rpname">{{ nameOf(p) }}<span v-if="p.id === you?.memberId" class="rpyou"> {{ t('shell.room.you') }}</span></span>
                    <span v-if="p.inAudio" class="rpaudio" role="img" :title="t('shell.room.audio.inAudio')" :aria-label="t('shell.room.audio.inAudio')" data-testid="room-in-audio"><RoomIcon name="mic" /></span>
                    <span v-if="p.isOwner" class="chip">{{ t('shell.room.owner') }}</span>
                    <span v-if="p.isPresenter" class="chip" data-testid="room-presenter">{{ t('shell.room.presenter') }}</span>
                    <button v-if="isPresenter && p.id !== you?.memberId" type="button" class="btn small" :data-testid="`room-hand-${p.id}`" :aria-label="t('shell.room.handOverTo', { name: nameOf(p) })" @click="hand(p.id)">{{ t('shell.room.handOver') }}</button>
                  </li>
                </ul>
                <p v-if="flags.audio && audio.full.value" class="rpnote">{{ t('shell.room.audio.full') }}</p>
                <button v-if="flags.take && !isPresenter" type="button" class="btn" @click="take">{{ t('shell.room.take') }}</button>
                <p class="rpnote rt-narrow-only">{{ t('shell.room.shareNote') }}</p>
              </template>

              <template v-else-if="panel === 'cases'">
                <div class="rtgroup rt-narrow">
                  <button type="button" class="rtb" :title="t('shell.room.previous')" :aria-label="t('shell.room.previous')" :disabled="index <= 0" @click="switchBy(-1)"><RoomIcon name="previous" /></button>
                  <button type="button" class="rtb" :title="t('shell.room.next')" :aria-label="t('shell.room.next')" :disabled="index === -1 || index >= candidates.length - 1" @click="switchBy(1)"><RoomIcon name="next" /></button>
                </div>
                <ul class="roomcases" data-testid="room-case-list">
                  <li v-for="c in candidates" :key="c.id">
                    <button type="button" :aria-current="c.id === snapshot.caseId" data-testid="room-case-option" @click="switchTo(c.id)">{{ caseDisplayTitle({ title: c.title }, t) }}</button>
                  </li>
                </ul>
              </template>

              <div v-else-if="panel === 'comments'" data-testid="room-comments">
                <p v-if="!comments || comments.length === 0">{{ t('shell.room.noComments') }}</p>
                <ul v-else class="roomcomments">
                  <li v-for="c in comments" :key="c.id"><strong>{{ c.author ?? t('shell.room.anonymous') }}</strong> {{ c.text }}</li>
                </ul>
              </div>

              <template v-else>
                <p>{{ t('shell.room.shareNote') }}</p>
                <p>{{ t('shell.room.inviteNote', { minutes: snapshot.timeoutMinutes }) }}</p>
              </template>
            </section>
          </template>
        </template>
      </main>

      <aside v-if="chatShown" id="room-chat" class="roomchat" :aria-label="t('shell.room.chat.title')" data-testid="room-chat" @keydown.esc.stop="closeChat">
        <div class="rchead">
          <h2>{{ t('shell.room.chat.title') }}</h2>
          <button type="button" class="rtb small" :title="t('shell.room.chat.close')" :aria-label="t('shell.room.chat.close')" data-testid="room-chat-close" @click="closeChat"><RoomIcon name="dismiss" /></button>
        </div>
        <p class="rcnote">{{ t('shell.room.chat.notSaved') }}</p>
        <p class="sr-only" aria-live="polite" data-testid="room-chat-live">{{ chatAnnouncement }}</p>
        <ol ref="chatList" class="rclist" data-testid="room-chat-list" @scroll="onChatScroll">
          <li v-if="chat.messages.value.length === 0" class="rcempty">{{ t('shell.room.chat.empty') }}</li>
          <li v-for="m in chat.messages.value" :key="m.id" :class="{ mine: m.memberId === you?.memberId }" data-testid="room-chat-message">
            <div class="rcmeta"><strong>{{ chatName(m) }}</strong> <time :datetime="m.sentAt">{{ chatTime(m.sentAt) }}</time></div>
            <div class="rctext" data-testid="room-chat-text">{{ m.text }}</div>
          </li>
        </ol>
        <p v-if="chatNotice" class="rcerr" role="alert" data-testid="room-chat-error">{{ chatNotice === 'rate' ? t('shell.room.chat.rate') : t('shell.room.chat.failed') }}</p>
        <p v-if="chatLeft <= 100" class="rcleft" data-testid="room-chat-left">{{ t('shell.room.chat.left', { n: chatLeft }) }}</p>
        <form class="rcform" @submit.prevent="sendChat">
          <textarea ref="chatInput" v-model="chatText" rows="2" :maxlength="chatMaxChars" :aria-label="t('shell.room.chat.input')" :placeholder="t('shell.room.chat.input')" data-testid="room-chat-input" @keydown="onChatKey" />
          <button type="submit" class="rtb" :title="t('shell.room.chat.send')" :aria-label="t('shell.room.chat.send')" :disabled="chat.sending.value || chatText.trim() === ''" data-testid="room-chat-send"><RoomIcon name="send" /></button>
        </form>
      </aside>
    </div>
  </div>
</template>
