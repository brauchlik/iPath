<script setup lang="ts">
import { computed, nextTick, reactive, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import type { RouteLocationRaw } from 'vue-router';
import { stripName } from '../content/fileName';
import { focusViewHandler } from '../content/focusView';
import type { StoredFile } from '../content/documentTree';
import { browserCanShow, fileSize } from '../content/gallery';
import { magnificationLabel } from '../content/magnification';
import { transport } from '../api/transport';
import { browserPdfEnvironment, canPreviewPdf, isPdf, pdfPreviewPath } from '../content/pdfPreview';
import { slideSource, viewerKind } from '../content/slideSource';
import FileIcon from './FileIcon.vue';
import FileName from './FileName.vue';
import ImageUnavailable from './ImageUnavailable.vue';
import MediaImage from './MediaImage.vue';
import Icon from './Icon.vue';
import SlideViewer from './SlideViewer.vue';
import { captureView, type Region, type ViewCapture } from '../content/viewRegion';

// A file open in the case page's images section (mockup 10): the viewer (an image, a .dzi.zip or a pyramid TIFF in
// OpenSeadragon; any other file as icon, name, size and a Download button), ‹ › as faint overlays, the thumbnails of every
// file of the level below, the optional description under it. The comments on this file slide in over the right side of the
// image when the toolbar's Comment (or c) opens them (commentsOpen). Steps replace the address, so Back leaves the images.
// The full-screen button (an icon, always in the top right corner of the picture) is the focus view's hook: it exists once the page registers it.
const props = defineProps<{
  files: readonly StoredFile[];
  index: number;
  previous: RouteLocationRaw | null;
  next: RouteLocationRaw | null;
  fileLink: (file: StoredFile) => RouteLocationRaw;
  commentsOpen: boolean;
  // The focus view shows the same file in its own viewer, so this one lets go of its picture meanwhile.
  paused?: boolean;
  accessionNo?: string | null;
  // The footer's "Download original" (canDownloadOriginal, decided by the page).
  canDownloadOriginal?: boolean;
  // VIEW1: the area to show when the slide opens (the page takes it from ?view=<commentId>).
  region?: Region | null;
}>();
const { t, locale } = useI18n();
// In the app a link cannot carry the device token: the original and the download open in the web UI, not here.
const linksWork = !transport().bearer;
// R19: a PDF shows inline in a frame where the browser can do that (not on a phone, not in the app); the Download button stays beside it.
const pdfCan = canPreviewPdf(browserPdfEnvironment(!linksWork));

const strip = ref<HTMLElement | null>(null);
// VIEW1: the comment box of a slide (a Wsi in the viewer) may save the area on screen with its comment; any other file offers no view.
const viewer = ref<InstanceType<typeof SlideViewer> | null>(null);
// The picture's width / height once the viewer knows it: on the phone the box takes its shape (no grey bands).
const aspect = ref<number | null>(null);
const brokenThumbnails = reactive(new Set<string>());
const current = computed(() => props.files[props.index] as StoredFile);
const kind = computed(() => viewerKind(current.value.file));
const source = computed(() => slideSource(current.value.file));
const viewCapture = computed<(() => ViewCapture | null) | null>(() => (current.value.file.kind === 'Wsi' && source.value && !props.paused ? () => captureView(viewer.value) : null));
const size = computed(() => fileSize(current.value.file.size, locale.value));
// A legacy File whose bytes are not found (yet) keeps its tile: name, no size, no download.
const missingFile = computed(() => kind.value === 'unavailable' && current.value.file.kind === 'File');
const pdfSrc = computed(() => (pdfCan && !missingFile.value && kind.value === 'download' && isPdf(current.value.file.contentType) ? pdfPreviewPath(current.value.file.download) : null));

// The current thumbnail stays in view when the strip scrolls sideways (the page itself does not move).
watch(() => props.index, async () => {
  await nextTick();
  const bar = strip.value;
  const thumb = bar?.querySelector<HTMLElement>('[aria-current="true"]');
  if (bar && thumb) bar.scrollLeft = thumb.offsetLeft - (bar.clientWidth - thumb.offsetWidth) / 2;
}, { immediate: true });
</script>

<template>
  <div class="viewer" :class="{ cm: commentsOpen }" data-testid="image-viewer" :data-kind="kind">
    <figure class="imgbox" :class="{ fileview: kind === 'download' }" :style="aspect ? { '--ar': String(aspect) } : undefined" data-testid="image-stage">
      <SlideViewer v-if="source && !paused" :key="current.id" ref="viewer" :source="source" :label="current.title" :region="region" @aspect="(w, h) => (aspect = w / h)" />
      <ImageUnavailable v-else-if="kind === 'unavailable' && !missingFile" />
      <div v-else-if="pdfSrc" :key="current.id" class="pdfbox" data-testid="pdf-box">
        <div class="pdfbar">
          <b class="fname">{{ current.title }}</b>
          <span class="fsize">{{ size }}</span>
          <a class="dl" :href="current.file.download" :download="current.file.originalFileName" data-testid="file-download"><Icon name="download" /> {{ t('shell.viewer.download') }}</a>
        </div>
        <iframe class="pdfframe" :src="pdfSrc" :title="current.title" data-testid="pdf-frame" />
      </div>
      <div v-else class="fbox" data-testid="file-box">
        <FileIcon class="ficon-big" />
        <b class="fname">{{ current.title }}</b>
        <span v-if="!missingFile" class="fsize">{{ size }}</span>
        <span class="fnote">{{ missingFile ? t('shell.viewer.fileUnavailable') : t('shell.viewer.noViewer') }}</span>
        <a v-if="!missingFile && linksWork" class="dl" :href="current.file.download" :download="current.file.originalFileName" data-testid="file-download"><Icon name="download" /> {{ t('shell.viewer.download') }}</a>
      </div>
      <RouterLink v-if="previous" class="ov l" :to="previous" replace :aria-label="t('shell.imageView.previous')" :title="`${t('shell.imageView.previous')} (←)`" data-testid="image-previous">
        <Icon name="chevron_left" size="28" />
      </RouterLink>
      <RouterLink v-if="next" class="ov r" :to="next" replace :aria-label="t('shell.imageView.next')" :title="`${t('shell.imageView.next')} (→)`" data-testid="image-next">
        <Icon name="chevron_right" size="28" />
      </RouterLink>
      <figcaption class="pos" aria-live="polite" :title="current.title" data-testid="image-position">
        <span>{{ t('shell.imageView.position', { n: index + 1, count: files.length }) }}</span> · {{ current.title }}<template v-if="magnificationLabel(current.magnification)"> · <span data-testid="image-magnification">{{ magnificationLabel(current.magnification) }}</span></template>
      </figcaption>
      <slot name="stage" />
      <button v-if="focusViewHandler && source" type="button" class="fs" :title="`${t('shell.imageView.focusView')} (f)`" :aria-label="t('shell.imageView.focusView')" aria-keyshortcuts="f" data-testid="focus-open" @click="focusViewHandler()">
        <Icon class="ic" name="fullscreen" size="24" />
      </button>
    </figure>
    <div v-show="commentsOpen" class="icm" data-testid="image-comments-panel"><slot name="comments" :view="viewCapture" /></div>
    <ul ref="strip" class="strip" :aria-label="t('shell.browse.images')" data-testid="image-strip">
      <li v-for="(file, i) in files" :key="file.id">
        <RouterLink
          class="sth" :to="fileLink(file)" replace :aria-current="i === index ? 'true' : undefined"
          :aria-label="t('shell.case.imageLabel', { n: i + 1, count: files.length, name: file.title })" :title="file.title" :data-image="file.id"
        >
          <MediaImage v-if="file.file.thumbnails && file.file.available && !brokenThumbnails.has(file.id)" :src="file.file.thumbnails.small" alt="" loading="lazy" @error="brokenThumbnails.add(file.id)" />
          <ImageUnavailable v-else-if="!file.file.available || file.file.thumbnails" compact />
          <FileIcon v-else compact />
          <span class="tn" data-testid="strip-name"><FileName :name="stripName(file, accessionNo ?? null)" /></span>
        </RouterLink>
      </li>
    </ul>
    <p v-if="current.description" class="fdesc" data-testid="file-description">{{ current.description }}</p>
    <slot name="edit" />
    <p v-if="kind !== 'unavailable' || missingFile" class="orig" data-testid="file-footer">
      <span class="ofn" data-testid="footer-name">{{ current.file.originalFileName }}</span><template v-if="!missingFile"> · <span data-testid="footer-size">{{ size }}</span></template>
      <template v-if="linksWork && kind === 'image' && browserCanShow(current.file.contentType)"> · <a :href="current.file.original" target="_blank" rel="noopener">{{ t('shell.case.openOriginal') }}</a></template>
      <template v-if="linksWork && canDownloadOriginal && !missingFile">
        · <a class="odl" :href="current.file.download" :download="current.file.originalFileName" data-testid="download-original">
          <Icon class="ic" name="download" />
          {{ t('shell.viewer.downloadOriginal') }}</a>
      </template>
    </p>
  </div>
</template>
