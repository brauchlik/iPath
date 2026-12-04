<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter, type RouteLocationRaw } from 'vue-router';
import type { CaseComment, CaseDetails } from '@ui/api/types';
import CaseClinical from '@ui/components/CaseClinical.vue';
import CaseDiscussion from '@ui/components/CaseDiscussion.vue';
import CaseFileViewer from '@ui/components/CaseFileViewer.vue';
import Icon from '@ui/components/Icon.vue';
import CaseGallery from '@ui/components/CaseGallery.vue';
import FocusView from '@ui/components/FocusView.vue';
import PersonName from '@ui/components/PersonName.vue';
import { caseDisplayTitle } from '@ui/content/caseSummary';
import { filePlace, type LevelMove } from '@ui/content/browse';
import { breadcrumb, folderFromQuery, folderLevel, galleryTiles, type StoredFile } from '@ui/content/documentTree';
import { focusViewHandler } from '@ui/content/focusView';
import { isStreamOpen } from '@ui/content/liveUpdates';
import { loadOutcome } from '@ui/content/loadOutcome';
import { hasViewer } from '@ui/content/slideSource';
import { regionToOpen } from '@ui/content/viewRegion';
import { useLevelKeys } from '@ui/content/useLevelKeys';
import { formatDate } from '@ui/i18n/formatDate';
import type { Locale } from '@ui/i18n/locale';
import PendingComments from '../components/PendingComments.vue';
import { data } from '../data';
import type { OutboxItem } from '../offline/types';
import { manager } from '../services';
import { entryPosition, markState, stampEntry, stepsToOverview, type OverviewMark } from './caseOverview';

// A case: the text, the image strip (a folder is a level), the comments, and one new comment on the case. Images and slides open in place
// in the shared viewer (the viewer fetches them with the device token) and full screen in the shared FocusView; swiping steps through the images of the level.
// VIEW1-APP: with a file open the page is the web's image page on a phone: the viewer, then "This image" (the comments on that file with the box; a slide's comment
// may save the area on screen) under the strip, then "Other comments" (read-only) below. It is a section of the page, not a sheet over the viewer, so the viewer's
// buttons are never covered and the keyboard has nothing to push; full screen has no comment box (close it to write). ?view=<commentId> opens the file at the saved area.
const { t, locale } = useI18n();
const route = useRoute();
const router = useRouter();

const caseId = computed(() => String(route.params.caseId));
const imageId = computed(() => (typeof route.params.imageId === 'string' ? route.params.imageId : null));
const status = ref<'loading' | 'ready' | 'notFound' | 'error'>('loading');
const errorKey = ref('');
const details = ref<CaseDetails | null>(null);
const shownTitle = computed(() => (details.value ? caseDisplayTitle(details.value, t) : ''));
const pageEl = ref<HTMLElement | null>(null);
const pendingItems = ref<OutboxItem[]>([]);
let sequence = 0;

const place = computed(() => (imageId.value && details.value ? filePlace(details.value.documents, imageId.value) : null));
const openFile = computed<StoredFile | null>(() => place.value?.files[place.value.index] ?? null);
const focusFiles = computed(() => (place.value?.files ?? []).filter((file) => hasViewer(file.file)));
const focusIndex = computed(() => focusFiles.value.findIndex((file) => file.id === openFile.value?.id));
const focusOpen = computed(() => route.query.focus === '1' && focusIndex.value >= 0);
let focusPushed = false;
const folderId = computed(() => (imageId.value ? (place.value?.path.at(-1)?.id ?? null) : folderFromQuery(route.query.folder)));
const level = computed(() => folderLevel(details.value?.documents ?? [], folderId.value));
const tiles = computed(() => galleryTiles(level.value.nodes));
const crumbs = computed(() => breadcrumb(t('shell.gallery.allImages'), level.value.path));
const hasDocuments = computed(() => (details.value?.documents.length ?? 0) > 0);
const fileLink = (target: StoredFile): RouteLocationRaw => `/cases/${caseId.value}/images/${target.id}`;
const focusLink = (target: StoredFile): RouteLocationRaw => ({ path: `/cases/${caseId.value}/images/${target.id}`, query: { focus: '1' } });
const neighbour = (offset: number): RouteLocationRaw | null => {
  const files = place.value?.files;
  const at = place.value?.index;
  const target = files && at !== undefined ? files[at + offset] : undefined;
  return target ? fileLink(target) : null;
};
const previous = computed(() => neighbour(-1));
const next = computed(() => neighbour(1));
// VIEW1: ?view=<commentId> opens the image at the area that comment saved (regionToOpen: unknown, hidden or misplaced ids are ignored).
const viewRegion = computed(() => regionToOpen(details.value?.comments ?? [], folderFromQuery(route.query.view), openFile.value?.id ?? null));

async function load(quiet = false) {
  const mine = ++sequence;
  if (!quiet) status.value = 'loading';
  const result = await data.caseDetails(caseId.value);
  if (mine !== sequence) return;
  if (!result.ok) {
    if (result.code === 'App.Locked') return;
    const outcome = loadOutcome(result);
    if (result.code === 'App.NeedsConnection') {
      errorKey.value = 'mobile.offline.needsConnection';
      status.value = 'error';
    } else if (outcome.kind === 'notFound') status.value = 'notFound';
    else if (outcome.kind === 'signedOut') return;
    else {
      errorKey.value = outcome.messageKey;
      status.value = 'error';
    }
    return;
  }

  details.value = result.data;
  status.value = 'ready';
  if (!quiet && result.data.state !== 'Draft') {
    void data.markVisited(result.data.id).then(() => {
      if (!isStreamOpen()) void data.refreshCounts();
    });
  }
}

// A comment of someone else's arrives with a refetch; our own is appended (blind opinions change what is shown: read the case again).
async function loadPending() {
  pendingItems.value = await data.pendingComments(caseId.value);
}

async function discard(id: string) {
  await data.discardPending(id);
  await loadPending();
}

// A comment written offline is not part of the case until the server has it: it shows under "Waiting to send".
async function addComment(comment: CaseComment) {
  const current = details.value;
  if (!current) return;
  if (data.isPending(comment.id)) {
    await loadPending();
    return;
  }

  if (!current.blindOpinions && !comment.form) {
    current.comments.push(comment);
    current.commentCount++;
    return;
  }

  await load(true);
}

function move(direction: LevelMove) {
  if (!openFile.value || focusOpen.value) return;
  if (direction === 'up') {
    void router.replace(`/cases/${caseId.value}`);
    return;
  }

  const target = direction === 'previous' ? previous.value : next.value;
  if (target) void router.replace(target);
}

// MOB7: "‹ Case" (in the top left corner of the open picture, and in full screen next to the close button) goes to the case overview in one step. The open file and full screen are
// entries of the history (a tile pushes the file, full screen pushes once more; paging and the arrows replace), so a plain replace would leave them behind and Back would
// step through them again. Instead the history goes back to the overview's own entry (vue-router numbers the entries: `position`), the entry Back would leave from anyway.
// Where that entry is, is written into the history entries themselves (history.state, see caseOverview.ts): this screen is mounted again after the app lock or the curtain
// and the web view can reload, and a variable of the screen would be gone then. Without such an entry in this case (opened from a link) the file's entry itself becomes the overview.
let overview: OverviewMark | null = null;
watch(() => [route.fullPath, imageId.value] as const, () => {
  const position = entryPosition(router);
  if (imageId.value === null && Number.isFinite(position)) overview = { caseId: caseId.value, position };
  else if (imageId.value !== null) stampEntry(router, overview);
  if (leaving && imageId.value === null) endLeaving(400);
}, { immediate: true, flush: 'post' });

// A double tap on "‹ Case" must not go back twice (go() lands later, so a second tap would compute the same step again), and the second tap of a double tap must not
// hit what lies under the button once the overview shows (in full screen the app bar's link to Home sits right there). So while the way back is under way, "‹ Case" does
// nothing more, and clicks anywhere are swallowed until 400 ms after the overview has landed.
let leaving = false;
let releaseClicks: (() => void) | null = null;
let leavingTimer: ReturnType<typeof setTimeout> | undefined;
const swallowClick = (event: Event) => {
  event.preventDefault();
  event.stopPropagation();
  event.stopImmediatePropagation();
};

function endLeaving(delay: number) {
  clearTimeout(leavingTimer);
  leavingTimer = setTimeout(() => {
    releaseClicks?.();
    releaseClicks = null;
    leaving = false;
  }, delay);
}

function toCase() {
  if (leaving) return;
  leaving = true;
  document.addEventListener('click', swallowClick, true);
  releaseClicks = () => document.removeEventListener('click', swallowClick, true);
  // If the overview never lands (nothing to go back to), the guard still ends.
  endLeaving(1500);
  const steps = stepsToOverview(router, caseId.value);
  if (steps !== null) {
    router.go(steps);
    return;
  }

  void router.replace(`/cases/${caseId.value}`);
}

function openFocus() {
  focusPushed = true;
  void router.push({ path: route.path, query: { ...route.query, focus: '1' }, state: markState(router) });
}

function closeFocus() {
  if (focusPushed) {
    focusPushed = false;
    router.back();
    return;
  }

  const query = { ...route.query };
  delete query.focus;
  void router.replace({ path: route.path, query, hash: route.hash });
}

// Paging in full screen replaces the address (the same entry), so Back would return to the file that full screen was entered from. The file
// last seen in full screen is the one the person expects when full screen ends: step the open file to it (Back, the close button, the same).
// The inline viewer stays paused until that step has landed, so it never mounts on the file full screen was entered from (a wrong picture, and its tiles fetched).
const focusSeen = ref<string | null>(null);
const inlinePaused = computed(() => focusOpen.value || (focusSeen.value !== null && focusSeen.value !== imageId.value));
watch(() => (focusOpen.value ? openFile.value?.id ?? null : null), (id) => {
  if (id) focusSeen.value = id;
});
watch(focusOpen, (open) => {
  if (open) return;
  focusPushed = false;
  const seen = focusSeen.value;
  const target = seen ? place.value?.files.find((file) => file.id === seen) : undefined;
  if (target && imageId.value && imageId.value !== target.id) {
    void router.replace(fileLink(target)).finally(() => {
      focusSeen.value = null;
    });
    return;
  }

  focusSeen.value = null;
});
// A file opened from the tiles: the picture, its full-screen button and its controls are brought on screen (the page was scrolled down to the tile).
watch(() => openFile.value !== null, async (open) => {
  if (!open) return;
  await nextTick();
  const box = pageEl.value?.querySelector<HTMLElement>('.imgbox');
  if (!box) return;
  const rect = box.getBoundingClientRect();
  if (rect.top < 60 || rect.top > window.innerHeight - 120) box.scrollIntoView({ block: 'start' });
});
watch(() => openFile.value !== null && hasViewer(openFile.value.file) && !focusOpen.value, (available) => {
  focusViewHandler.value = available ? openFocus : null;
}, { immediate: true });
onBeforeUnmount(() => {
  focusViewHandler.value = null;
  clearTimeout(leavingTimer);
  releaseClicks?.();
});

useLevelKeys({
  move,
  keys: {
    f: () => {
      const focusView = focusViewHandler.value;
      if (focusOpen.value || !openFile.value || !focusView) return false;
      focusView();
    },
  },
  swipeOn: pageEl,
});
watch(caseId, () => {
  void load();
  void loadPending();
});
// The copy changed (a sync, a live event, the full answer arrived, the outbox was sent): read the case again, quietly.
watch(() => manager.revisions.get(caseId.value), () => {
  void load(true);
  void loadPending();
});
onMounted(() => {
  void load();
  void loadPending();
});
const date = (iso: string) => formatDate(iso, locale.value as Locale);
</script>

<template>
  <main ref="pageEl" class="m-page m-case" data-testid="case-screen">
    <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <p v-else-if="status === 'notFound'" class="note bad" role="alert" data-testid="case-not-found">{{ t('mobile.case.notFound') }}</p>
    <template v-else-if="status === 'error'">
      <div class="note bad" role="alert">{{ t(errorKey) }}</div>
      <button type="button" class="sbtn" @click="load()">{{ t('shell.retry') }}</button>
    </template>
    <template v-else-if="details">
      <h1 class="m-title" data-testid="case-title">{{ caseDisplayTitle(details, t) }}</h1>
      <p v-if="details.subtitle" class="m-subtitle">{{ details.subtitle }}</p>
      <p class="m-meta">
        {{ t('shell.caseList.from') }} <PersonName :person="details.owner" /> · {{ date(details.enteredOn) }} · {{ details.groupName }}
      </p>
      <CaseClinical class="block" :details="details" heading-id="clinical-heading" :collapsed="openFile !== null" />
      <CaseGallery
        v-if="hasDocuments" :case-id="details.id" :tiles="tiles" :folders="level.nodes" :crumbs="crumbs"
        :description="level.path.at(-1)?.description ?? null" :highlight-id="null" :open-file="openFile"
      >
        <template v-if="openFile && place" #viewer>
          <CaseFileViewer
            :files="place.files" :index="place.index" :previous="previous" :next="next" :file-link="fileLink"
            comments-open :paused="inlinePaused" :accession-no="details.accessionNo" :region="viewRegion"
          >
            <template #comments="{ view }">
              <CaseDiscussion
                id-prefix="iv" data-testid="image-comments" phone :post="data.postComment"
                :case-id="details.id" :comments="details.comments" :comment-count="details.commentCount"
                :comments-hidden="details.commentsHidden" :images="details.images" :can-comment="details.canComment"
                :blind-opinions="details.blindOpinions" :hidden-opinion-count="details.hiddenOpinionCount"
                :can-reveal-opinions="false" :group-id="details.groupId" :writable-types="details.writableCommentTypes"
                :document-id="openFile.id" :documents="details.documents" :current-view="view" @posted="addComment" @changed="load(true)"
              />
            </template>
            <template #stage>
              <a class="m-back" :href="`#/cases/${details.id}`" :title="shownTitle" :aria-label="`${t('shell.case.backToCaseLabel')}: ${shownTitle}`" data-testid="back-to-case" @click.prevent="toCase">
                <Icon class="chev" name="chevron_left" size="28" /><span class="label">{{ t('shell.case.backToCase') }}</span>
              </a>
            </template>
          </CaseFileViewer>
        </template>
      </CaseGallery>
      <FocusView
        v-if="focusOpen && openFile && place" full-viewport :title="shownTitle" :files="focusFiles"
        :index="focusIndex" :file-link="focusLink" :comment-count="0" :region="viewRegion" back-to-case @close="closeFocus" @case="toCase"
      />
      <CaseDiscussion
        class="block" :data-testid="openFile ? 'other-comments' : 'discussion'" phone :post="data.postComment" :others-of="openFile?.id ?? null"
        :case-id="details.id" :comments="details.comments" :comment-count="details.commentCount"
        :comments-hidden="details.commentsHidden" :images="details.images" :can-comment="details.canComment"
        :blind-opinions="details.blindOpinions" :hidden-opinion-count="details.hiddenOpinionCount"
        :can-reveal-opinions="false" :group-id="details.groupId" :writable-types="details.writableCommentTypes"
        :morphology="details.commentMorphology" :morphology-value-set="details.valueSets?.effectiveMorphology" :comment-forms="details.commentForms"
        :documents="details.documents" @posted="addComment" @changed="load(true)"
      />
      <PendingComments :items="pendingItems" @discard="discard" />
    </template>
  </main>
</template>
