<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, reactive, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute } from 'vue-router';
import { pictureDiagnostics, transport, type PictureProblem } from '../api/transport';
import type { DocumentNode } from '../api/types';
import { kindCounts } from '../content/browse';
import type { Crumb, GalleryTile, StoredFile } from '../content/documentTree';
import { fileSize, step } from '../content/gallery';
import { safeLink } from '../content/linkify';
import { magnificationLabel } from '../content/magnification';
import FileIcon from './FileIcon.vue';
import FileName from './FileName.vue';
import Icon from './Icon.vue';
import ImageUnavailable from './ImageUnavailable.vue';
import MediaImage from './MediaImage.vue';

// The images section of the case page, one level of the case's documents at a time: all small in a grid that wraps with
// the width (no fixed column count): every file (V1a: an image or a slide with its thumbnail, a slide with a WSI badge, any
// other file with the file icon, name and size), folders and external slides in order. A click on a file never downloads:
// it opens in place (its own address, the viewer slot replaces the grid); an external slide opens the viewer on its own
// server in a new tab, without opener or referrer. Folder tiles and the breadcrumb ("Images › Stains › p120") are links
// (?folder=), so Back and a reload keep the place. highlightId: the file the viewer's Up came back from.
const props = withDefaults(defineProps<{
  caseId: string;
  tiles: readonly GalleryTile[];
  folders: readonly DocumentNode[];
  crumbs: readonly Crumb[];
  description: string | null;
  highlightId: string | null;
  // The file open in place (its title ends the breadcrumb); the viewer slot is shown instead of the tiles.
  openFile?: StoredFile | null;
}>(), { openFile: null });
const { t, locale } = useI18n();
const route = useRoute();

// A thumbnail that fails to load shows a calm placeholder, never the browser's broken image. The tiles use the small (160 px) one only.
// In the app (token) a failed thumbnail is asked once more after RETRY_AFTER_MS (a hiccup of the connection or a proxy is then not a permanent placeholder), unless
// the failure cannot go away (an address that is refused or missing). More than that is never automatic: a tile that is still failed is asked again (once, with its
// own retry) only when the case answer is read again or the gallery is shown again (MOB7B).
const RETRY_AFTER_MS = 3000;
const failures = reactive<Record<string, boolean>>({});
const failed = (id: string) => failures[id] === true;
// Attempts of a tile in this appearance (also the key of its picture: a new attempt is a new MediaImage), and the timers of the retries waiting.
const attempts = reactive<Record<string, number>>({});
const waiting = new Map<string, ReturnType<typeof setTimeout>>();
// Why a tile failed (the last attempt), kept only when the build installed diagnostics (the app's test builds); the line under the placeholder is theirs to word.
const problems = reactive<Record<string, PictureProblem>>({});
// Only what can pass: a connection or proxy hiccup (network, a page that is not a picture), a server that is busy or erred (5xx, 408). Never a refused or missing address, an
// unexpected error, or a refusal that repeats itself (401, 403, 404, 429: asking again adds load, and for 429 exactly when the server asked for less).
const canGoAway = (problem?: PictureProblem) => problem !== undefined && (problem.reason === 'network' || problem.reason === 'notAPicture'
  || (problem.reason === 'http' && problem.status !== null && (problem.status >= 500 || problem.status === 408)));
const onThumbnailError = (id: string, problem?: PictureProblem) => {
  if (problem && pictureDiagnostics()) problems[id] = problem;
  if (transport().bearer && (attempts[id] ?? 1) < 2 && canGoAway(problem)) {
    attempts[id] = attempts[id] ?? 1;
    if (!waiting.has(id)) {
      waiting.set(id, setTimeout(() => {
        waiting.delete(id);
        attempts[id] = (attempts[id] ?? 1) + 1;
      }, RETRY_AFTER_MS));
    }

    return;
  }

  failures[id] = true;
};
const attemptKey = (id: string) => `${id}:${attempts[id] ?? 1}`;
const whyNot = (id: string): string | null => {
  const problem = problems[id];
  return problem ? pictureDiagnostics()?.describe(problem, attempts[id] ?? 1) ?? null : null;
};

// The case answer was read again (a sync, a live event): the tiles that gave up get one more try, with their own single retry.
watch(() => props.tiles, () => {
  if (!transport().bearer) return;
  for (const id of Object.keys(failures)) {
    if (!failures[id]) continue;
    failures[id] = false;
    attempts[id] = 1;
  }
});
onBeforeUnmount(() => {
  for (const timer of waiting.values()) clearTimeout(timer);
  waiting.clear();
});

const grid = ref<HTMLElement | null>(null);
const crumbNav = ref<HTMLElement | null>(null);

const count = computed(() => props.tiles.filter((tile) => tile.kind === 'image' || tile.kind === 'wsi' || tile.kind === 'file').length);
const levelId = computed(() => props.crumbs.at(-1)?.folderId ?? null);
const inFolder = computed(() => props.crumbs.length > 1);
const showLevel = computed(() => inFolder.value || props.openFile !== null);

const folderLink = (folderId: string | null) => ({ path: route.path, query: folderId ? { folder: folderId } : {} });
const fileLink = (id: string) => `/cases/${props.caseId}/images/${id}`;

function label(tile: StoredFile & { fileIndex: number }) {
  return t('shell.case.imageLabel', { n: tile.fileIndex + 1, count: count.value, name: tile.title });
}

// "3 images", "2 images · 1 folder": what a folder holds, by kind.
function folderSummary(folderId: string) {
  const folder = props.folders.find((f) => f.id === folderId);
  const counts = kindCounts(folder?.children ?? []);
  const parts = [
    counts.images > 0 ? t('shell.gallery.images', counts.images) : null,
    counts.files > 0 ? t('shell.gallery.files', counts.files) : null,
    counts.folders > 0 ? t('shell.gallery.folders', counts.folders) : null,
    counts.slides > 0 ? t('shell.gallery.slides', counts.slides) : null,
    counts.other > 0 ? t('shell.gallery.other', counts.other) : null,
  ].filter((part): part is string => part !== null);
  return parts.length > 0 ? parts.join(' · ') : t('shell.gallery.empty');
}

// The link that was clicked is gone after a change of level; put the focus on the folder just left (going up) or on
// the breadcrumb (going down), unless it is already somewhere else (the title line's Up stays where it was, so it counts as gone).
watch(levelId, async (_, left) => {
  await nextTick();
  const active = document.activeElement;
  if (active !== null && active !== document.body && !active.closest('.level, .browse')) return;
  const tile = left ? grid.value?.querySelector<HTMLElement>(`[data-folder="${CSS.escape(left)}"]`) : null;
  (tile ?? crumbNav.value?.querySelector<HTMLElement>('[aria-current="page"]'))?.focus();
});

// Back from the image view: the image it showed gets the focus (and the highlight).
watch(
  () => [props.highlightId, props.tiles] as const,
  async ([id]) => {
    if (!id) return;
    await nextTick();
    const tile = grid.value?.querySelector<HTMLElement>(`[data-image="${CSS.escape(id)}"]`);
    tile?.focus({ preventScroll: true });
    tile?.scrollIntoView({ block: 'center' });
  },
  { immediate: true, flush: 'post' },
);

function onTileKey(event: KeyboardEvent, tileIndex: number) {
  const moves: Record<string, number> = { ArrowRight: 1, ArrowLeft: -1 };
  let next: number;
  if (event.key in moves) next = step(tileIndex, moves[event.key] as number, props.tiles.length);
  else if (event.key === 'Home') next = 0;
  else if (event.key === 'End') next = props.tiles.length - 1;
  else return;

  event.preventDefault();
  grid.value?.querySelectorAll<HTMLElement>('[data-tile]')[next]?.focus();
}
</script>

<template>
  <section class="block gallery" :class="{ opened: openFile }" aria-labelledby="gallery-heading" data-testid="gallery">
    <h2 id="gallery-heading" class="sec-h" :class="{ 'sr-only': showLevel }">{{ t('shell.gallery.heading') }} <span class="count">{{ count }}</span></h2>
    <div v-if="showLevel" class="level" data-testid="folder-level">
      <nav ref="crumbNav" class="crumbs" :aria-label="t('shell.case.folders')" data-testid="breadcrumb">
        <ol>
          <li v-for="(crumb, index) in crumbs" :key="crumb.folderId ?? ''">
            <span v-if="index === crumbs.length - 1 && !openFile" class="crumb" aria-current="page" tabindex="-1">{{ crumb.title }}</span>
            <RouterLink v-else v-slot="{ href, navigate }" :to="folderLink(crumb.folderId)" custom>
              <a class="crumb" :href="href" @click="navigate">{{ crumb.title }}</a>
            </RouterLink>
          </li>
          <li v-if="openFile"><span class="crumb" aria-current="page" data-testid="crumb-image">{{ openFile.title }}</span></li>
        </ol>
      </nav>
    </div>
    <slot v-if="openFile" name="viewer" />
    <template v-else>
      <p v-if="inFolder && description" class="ldesc" data-testid="folder-description">{{ description }}</p>
      <p v-if="tiles.length === 0" class="lempty">{{ t('shell.case.folderEmpty') }}</p>
      <ul v-else ref="grid" class="gtiles">
        <li v-for="(tile, index) in tiles" :key="tile.id">
          <RouterLink
            v-if="tile.kind === 'image' || tile.kind === 'wsi' || tile.kind === 'file'" class="th" :class="[`k-${tile.kind}`, { hl: tile.id === highlightId }]"
            :to="fileLink(tile.id)" :aria-label="label(tile)" :title="tile.title" :data-position="tile.file.position" :data-tile="index"
            :data-image="tile.id" :data-kind="tile.kind" @keydown="onTileKey($event, index)"
          >
            <MediaImage
              v-if="tile.file.thumbnails && tile.file.available && !failed(tile.id)" :key="attemptKey(tile.id)"
              :src="tile.file.thumbnails.small" alt="" loading="lazy" @error="onThumbnailError(tile.id, $event)"
            />
            <ImageUnavailable v-else-if="tile.kind !== 'file' && (!tile.file.available || tile.file.thumbnails)" compact :reason="whyNot(tile.id)" />
            <FileIcon v-else class="tileicon" />
            <span v-if="tile.kind === 'wsi'" class="badge" data-testid="wsi-badge">WSI</span>
            <span class="cap" data-testid="tile-name">
              <b v-if="tile.stain" class="stain">{{ tile.stain }}</b>
              <span :class="tile.stain ? 'fnm' : 'tname'"><FileName :name="tile.title" /></span>
              <span v-if="magnificationLabel(tile.magnification)" class="tmag" data-testid="tile-magnification">{{ magnificationLabel(tile.magnification) }}</span>
              <span v-if="tile.kind !== 'image' && tile.file.available" class="tsub">{{ fileSize(tile.file.size, locale) }}</span>
            </span>
          </RouterLink>
          <a
            v-else-if="tile.kind === 'slide' && safeLink(tile.url)" class="st" :href="safeLink(tile.url)!.href" target="_blank"
            rel="noopener noreferrer" :title="tile.url" :data-tile="index" data-testid="slide-tile"
            :aria-label="t('shell.case.openSlide', { host: tile.host, title: tile.title ?? '' })"
            @keydown="onTileKey($event, index)"
          >
            <Icon class="sicon" name="image" />
            <span class="tname">{{ t('shell.case.slideTile', { host: tile.host }) }}<Icon class="xmark" name="open_in_new" size="14" /></span>
            <span v-if="tile.title" class="tsub">{{ tile.title }}</span>
          </a>
          <RouterLink v-else-if="tile.kind === 'folder'" v-slot="{ href, navigate }" :to="folderLink(tile.id)" custom>
            <a
              class="ft" :href="href" :data-tile="index" :data-folder="tile.id"
              :aria-label="t('shell.case.openFolder', { title: tile.title, items: folderSummary(tile.id) })" :title="tile.title"
              @click="navigate" @keydown="onTileKey($event, index)"
            >
              <svg class="ficon" viewBox="0 0 48 40" aria-hidden="true">
                <path d="M3 7a4 4 0 0 1 4-4h11l5 5h18a4 4 0 0 1 4 4v21a4 4 0 0 1-4 4H7a4 4 0 0 1-4-4z" opacity=".22" />
                <path d="M3 13h42v20a4 4 0 0 1-4 4H7a4 4 0 0 1-4-4z" opacity=".85" />
              </svg>
              <span class="tname">{{ tile.title }}</span>
              <span class="tsub">{{ folderSummary(tile.id) }}</span>
            </a>
          </RouterLink>
          <span v-else class="ot" :data-tile="index" tabindex="0" @keydown="onTileKey($event, index)">{{ tile.title }}</span>
        </li>
      </ul>
    </template>
  </section>
</template>
