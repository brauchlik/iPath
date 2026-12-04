<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { RouterLink } from 'vue-router';
import { useI18n } from 'vue-i18n';
import type { StoredFile } from '../content/documentTree';
import { commentThumbnail } from '../content/commentThumbnail';
import ImageUnavailable from './ImageUnavailable.vue';
import MediaImage from './MediaImage.vue';

// VIEW1: the small picture on a comment about an image or a slide, and the link to the image page. An image, and a slide
// without a view: the file's own `small` thumbnail (the one the image strip loads). A slide with a view: the crop the browser
// captured when the comment was sent; without one (no capture was possible), the slide's `small` thumbnail with a frame at the
// area. It sits at the right of the comment's text, small: longest side commentThumbnailSize (the one named size, handed to the CSS as
// --cth-size). A click opens the image page, for a view pre-zoomed to the area (?view=<commentId>). A folder, a file and an external slide
// get no picture at all (document is null or not a stored file): the caller shows its text. Shared with the app, which imports it.
const props = defineProps<{
  comment: { id: string; documentId: string | null; viewRegion?: { x: number; y: number; width: number; height: number; thumbnail?: string | null } | null };
  caseId: string;
  // The stored file the comment is about (documentTree.storedFile), or null.
  document: StoredFile | null;
  // Who wrote it and when, as the page shows them: they make the link's name distinct among the thumbnails of a list.
  author?: string | null;
  when?: string | null;
}>();
const { t } = useI18n();
const commentThumbnailSize = 60;
const sizeVar = { '--cth-size': `${commentThumbnailSize}px` };

const picture = computed(() => commentThumbnail(props.comment, props.caseId, props.document));
// "Go to the marked area, comment by Ann, 27 Nov 2026, 10:00": every link of a list has its own name (the picture itself has no alt text).
const label = computed(() => {
  const what = t(picture.value?.mode === 'image' ? 'shell.commentView.openImage' : 'shell.commentView.goToArea');
  return props.author ? t('shell.commentView.linkName', { what, author: props.author, when: props.when ?? '' }) : what;
});
// An address that does not load, or a crop that cannot be shown, ends in the quiet placeholder instead of a broken picture.
const broken = ref(false);
watch(() => [props.comment.id, props.document?.id], () => (broken.value = false));
const frame = computed(() => {
  const view = picture.value?.mode === 'frame' ? props.comment.viewRegion : null;
  return view ? { left: `${view.x * 100}%`, top: `${view.y * 100}%`, width: `${view.width * 100}%`, height: `${view.height * 100}%` } : null;
});
</script>

<template>
  <RouterLink
    v-if="picture" class="cth" :to="picture.to" :data-mode="picture.mode" :style="sizeVar" data-testid="comment-thumbnail"
    :aria-label="label"
  >
    <img v-if="picture.mode === 'crop' && !broken" class="cth-img" :src="picture.crop ?? undefined" alt="" data-testid="comment-thumbnail-crop" @error="broken = true">
    <span v-else-if="picture.small && !broken" class="cth-box">
      <MediaImage :src="picture.small" alt="" loading="lazy" @error="broken = true" />
      <span v-if="frame" class="cth-frame" :style="frame" data-testid="comment-thumbnail-frame" />
    </span>
    <ImageUnavailable v-else compact />
  </RouterLink>
</template>
