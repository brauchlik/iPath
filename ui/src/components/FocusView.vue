<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, useSlots } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter, type RouteLocationRaw } from 'vue-router';
import { isTypingTarget, swipeMove } from '../content/browse';
import type { StoredFile } from '../content/documentTree';
import { slideSource } from '../content/slideSource';
import { preloadPicture, wantPictures } from '../content/pictureHold';
import { slidePlace } from '../content/slideShow';
import Icon from './Icon.vue';
import ImageUnavailable from './ImageUnavailable.vue';
import MediaImage from './MediaImage.vue';
import SlideViewer from './SlideViewer.vue';
import { captureView, type Region, type ViewCapture } from '../content/viewRegion';

// The focus view (mockup 11): the open file full screen on black, in the same viewer as the image view. Desktop: a slim top
// bar (where you are, 💬 comments on this file as a panel on the right, ✕) and the thumbnails at the bottom stay; ‹ ›
// overlays and the zoom buttons fade after ~2 s without the mouse. Phone: no bars; a tap brings the controls back, Android is
// asked for full screen and landscape (an iPhone cannot lock the orientation, it just fills the screen), a swipe pages
// only while the picture is not zoomed in; the arrows and the position ("3 / 7") stay on screen (dimmed when idle, never gone), because a
// control that vanishes cannot be found on a small screen. In the mobile app (`fullViewport`), the browser Fullscreen API and orientation lock
// are skipped so the fixed full-viewport overlay works inside the WebView and supports portrait/landscape rotation. ← → page,
// c comments, f / Esc / ✕ close (Esc closes the comments first). The address (?focus=1, set by the page) keeps the view, so
// Back closes it. files: the level's files the viewer can show, or in the slide show (folders: the folder title of each file,
// null at the root) every viewable file of the case, and the top bar names the place ("Stains · 2 / 4").
const props = defineProps<{
  title: string;
  files: readonly StoredFile[];
  index: number;
  fileLink: (file: StoredFile) => RouteLocationRaw;
  commentCount: number;
  folders?: readonly (string | null)[];
  fullViewport?: boolean;
  // MOB7 (the app): a "‹ Case" action next to the close button that ends on the case overview in one step (the page decides how, and keeps the history clean).
  backToCase?: boolean;
  // VIEW1: the area to show when the slide opens (the page takes it from ?view=<commentId>).
  region?: Region | null;
}>();
const emit = defineEmits<{ close: []; case: [] }>();
const { t } = useI18n();
const router = useRouter();
const slots = useSlots();

// A thumbnail of the strip that cannot be loaded shows the same calm placeholder as the case page's tiles (not an empty box).
const brokenThumbnails = reactive(new Set<string>());
const root = ref<HTMLElement | null>(null);
const idle = ref(false);
const commentsOpen = ref(false);
const zoomed = ref(false);
const current = computed(() => props.files[props.index] as StoredFile);
const source = computed(() => slideSource(current.value.file));
// VIEW1: the comment box of a slide (a Wsi) may save the area on screen with its comment; any other file offers no view.
const viewer = ref<InstanceType<typeof SlideViewer> | null>(null);
const viewCapture = computed<(() => ViewCapture | null) | null>(() => (current.value.file.kind === 'Wsi' && source.value ? () => captureView(viewer.value) : null));
const previous = computed(() => props.files[props.index - 1] ?? null);
const next = computed(() => props.files[props.index + 1] ?? null);
const place = computed(() => {
  const folder = props.folders?.[props.index];
  if (folder === undefined) return null;
  return t('shell.focus.slidePlace', slidePlace({ file: current.value, folder }, props.index, props.files.length, t('shell.gallery.allImages')));
});
const phone = '(max-width: 700px), (max-height: 500px)';
// The thumbnail strip is hidden by the style on a phone; it is not rendered then either, because in the app every thumbnail is a request of
// its own (uncached, ADR 0002) and a hidden strip would still load all of them each time the view opens. A rotation can change it.
const phoneQuery = typeof window.matchMedia === 'function' ? window.matchMedia(phone) : null;
const stripShown = ref(!phoneQuery?.matches);
const onPhoneChange = () => {
  stripShown.value = !phoneQuery?.matches;
};
let idleTimer: ReturnType<typeof setTimeout> | undefined;
let opener: Element | null = null;
let start: { x: number; y: number; t: number } | null = null;

function show() {
  idle.value = false;
  clearTimeout(idleTimer);
  idleTimer = setTimeout(() => {
    idle.value = true;
  }, 2000);
}

// MOB7: the picture is shown (its first tiles are in): only now the neighbours are loaded in the background, the one before and the one after, nothing further.
// Slides are skipped (see content/pictureHold.ts). What is held for any other picture is let go.
function onShown() {
  const neighbours = [previous.value, next.value];
  const around = neighbours.map((file) => (file ? slideSource(file.file) : null));
  wantPictures([source.value, ...around].flatMap((s) => (s?.kind === 'image' ? [s.url] : [])));
  neighbours.forEach((file, i) => preloadPicture(around[i] ?? null, file?.file.size));
}

function go(file: StoredFile | null) {
  if (file) void router.replace(props.fileLink(file));
}

function onKey(event: KeyboardEvent) {
  show();
  if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey || event.isComposing || isTypingTarget(event.target)) return;
  const action: Record<string, () => void> = {
    ArrowLeft: () => go(previous.value),
    ArrowRight: () => go(next.value),
    c: () => {
      if (slots.comments) commentsOpen.value = !commentsOpen.value;
    },
    f: () => emit('close'),
    Escape: () => {
      if (commentsOpen.value) commentsOpen.value = false;
      else emit('close');
    },
  };
  const run = action[event.key];
  if (run) {
    event.preventDefault();
    run();
  }
}

function onTouchStart(event: TouchEvent) {
  show();
  const touch = event.touches[0];
  start = event.touches.length === 1 && touch && !zoomed.value ? { x: touch.clientX, y: touch.clientY, t: event.timeStamp } : null;
}

function onTouchEnd(event: TouchEvent) {
  const touch = event.changedTouches[0];
  if (!start || !touch || zoomed.value) return;
  const move = swipeMove(touch.clientX - start.x, touch.clientY - start.y, event.timeStamp - start.t);
  start = null;
  if (move) go(move === 'next' ? next.value : previous.value);
}

async function enterFullScreen() {
  if (props.fullViewport || !window.matchMedia(phone).matches || !root.value?.requestFullscreen) return;
  try {
    await root.value.requestFullscreen();
    await (screen.orientation as ScreenOrientation & { lock?: (orientation: string) => Promise<void> }).lock?.('landscape');
  } catch {
    // iPhone and desktop browsers refuse; the view fills the window anyway.
  }
}

function leaveFullScreen() {
  if (props.fullViewport) return;
  try {
    screen.orientation?.unlock?.();
    if (document.fullscreenElement) void document.exitFullscreen();
  } catch {
    // Nothing was locked.
  }
}

// The phone's own way out of full screen (a swipe from the edge) closes the view as well.
function onFullScreenChange() {
  if (!props.fullViewport && !document.fullscreenElement && window.matchMedia(phone).matches) emit('close');
}

onMounted(async () => {
  opener = document.activeElement;
  document.documentElement.classList.add('focus-open');
  window.addEventListener('keydown', onKey);
  phoneQuery?.addEventListener('change', onPhoneChange);
  if (!props.fullViewport) document.addEventListener('fullscreenchange', onFullScreenChange);
  show();
  await nextTick();
  root.value?.focus();
  await enterFullScreen();
});

onBeforeUnmount(() => {
  wantPictures([]);
  clearTimeout(idleTimer);
  window.removeEventListener('keydown', onKey);
  phoneQuery?.removeEventListener('change', onPhoneChange);
  if (!props.fullViewport) document.removeEventListener('fullscreenchange', onFullScreenChange);
  document.documentElement.classList.remove('focus-open');
  leaveFullScreen();
  if (opener instanceof HTMLElement && opener.isConnected) opener.focus();
});
</script>

<template>
  <div
    ref="root" class="focus" :class="{ idle, cm: commentsOpen }" role="dialog" aria-modal="true" :aria-label="t('shell.focus.label', { title: current.title })"
    tabindex="-1" data-testid="focus-view" @mousemove="show" @pointerdown="show" @touchstart.passive="onTouchStart" @touchend.passive="onTouchEnd"
  >
    <div class="fbar" :class="{ 'with-case': backToCase }" data-testid="focus-bar">
      <span class="fcrumb">{{ title }} › <template v-if="place"><b data-testid="focus-place">{{ place }}</b> · {{ current.title }}</template><template v-else>{{ t('shell.gallery.allImages') }} › <b>{{ current.title }}</b> <span class="fcount">({{ index + 1 }} / {{ files.length }})</span></template></span>
      <button v-if="backToCase" type="button" class="fbtn" :aria-label="t('shell.case.backToCaseLabel')" data-testid="focus-case" @click="emit('case')"><Icon name="arrow_back" size="18" /> {{ t('shell.case.backToCase') }}</button>
      <button v-if="$slots.comments" type="button" class="fbtn" :aria-pressed="commentsOpen" aria-keyshortcuts="c" data-testid="focus-comments-toggle" @click="commentsOpen = !commentsOpen">
        <Icon name="comment" size="18" /> {{ t('shell.focus.comments', { n: commentCount }) }}
      </button>
      <button type="button" class="fbtn" :title="`${t('shell.focus.close')} (Esc)`" :aria-label="t('shell.focus.close')" data-testid="focus-close" @click="emit('close')"><Icon name="close" size="18" /></button>
    </div>
    <div class="fstage">
      <SlideViewer v-if="source" ref="viewer" :source="source" :label="current.title" :region="region" @zoomed="zoomed = $event" @shown="onShown" />
    </div>
    <div class="ftop">
      <span>{{ title }}</span>
      <span class="fcount">{{ place ?? t('shell.imageView.position', { n: index + 1, count: files.length }) }} · {{ current.title }}</span>
      <button v-if="backToCase" type="button" class="fround fcase" :aria-label="t('shell.case.backToCaseLabel')" data-testid="focus-top-case" @click="emit('case')"><Icon name="arrow_back" size="20" /> {{ t('shell.case.backToCase') }}</button>
      <button type="button" class="fround x" :title="`${t('shell.focus.close')} (Esc)`" :aria-label="t('shell.focus.close')" data-testid="focus-top-close" @click="emit('close')"><Icon name="close" size="22" /></button>
    </div>
    <button v-if="previous" type="button" class="fround fnav l" :title="`${t('shell.imageView.previous')} (←)`" :aria-label="t('shell.imageView.previous')" data-testid="focus-previous" @click="go(previous)"><Icon name="chevron_left" size="28" /></button>
    <button v-if="next" type="button" class="fround fnav r" :title="`${t('shell.imageView.next')} (→)`" :aria-label="t('shell.imageView.next')" data-testid="focus-next" @click="go(next)"><Icon name="chevron_right" size="28" /></button>
    <p class="fpos" aria-live="polite" data-testid="focus-position">{{ place ?? t('shell.imageView.position', { n: index + 1, count: files.length }) }}</p>
    <ul v-if="stripShown" class="fthumbs" :aria-label="t('shell.browse.images')" data-testid="focus-strip">
      <li v-for="(file, i) in files" :key="file.id">
        <button type="button" class="fth" :aria-current="i === index ? 'true' : undefined" :aria-label="t('shell.case.imageLabel', { n: i + 1, count: files.length, name: file.title })" :title="file.title" @click="go(file)">
          <MediaImage v-if="file.file.thumbnails && !brokenThumbnails.has(file.id)" :src="file.file.thumbnails.small" alt="" loading="lazy" @error="brokenThumbnails.add(file.id)" />
          <ImageUnavailable v-else compact />
        </button>
      </li>
    </ul>
    <aside v-if="$slots.comments" v-show="commentsOpen" class="cpanel" :aria-label="t('shell.imageView.thisImage')" data-testid="focus-comments-panel">
      <slot name="comments" :close="() => (commentsOpen = false)" :view="viewCapture" />
    </aside>
    <p class="fhint">{{ t('shell.focus.hint') }}</p>
  </div>
</template>
