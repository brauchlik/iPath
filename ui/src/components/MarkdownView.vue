<script setup lang="ts">
import { computed } from 'vue';
import { renderMarkdown } from '../content/sanitize';

// Shows a Markdown text of news, the front page, pages and terms. This is the ONLY place that renders text with v-html, and only what
// renderMarkdown returns (raw HTML off, no images, DOMPurify with a tag list, http/https/mailto and relative links only).
const props = withDefaults(defineProps<{ source: string; headingOffset?: number }>(), { headingOffset: 0 });
const html = computed(() => renderMarkdown(props.source, props.headingOffset));
</script>

<template>
  <!-- eslint-disable-next-line vue/no-v-html -- the one renderer's output (see renderMarkdown) -->
  <div class="md" v-html="html" />
</template>
