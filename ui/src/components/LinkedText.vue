<script setup lang="ts">
import { computed } from 'vue';
import { linkify } from '../content/linkify';

// Plain text with its web addresses as links (linkify.ts). Text is only ever interpolated, never parsed as HTML; a link
// shows its host and the external mark, the whole address in its title, and opens in a new tab without opener or
// referrer, like the links in legacy HTML.
const props = defineProps<{ text: string }>();
const segments = computed(() => linkify(props.text));
</script>

<template>
  <template v-for="(segment, index) in segments" :key="index">
    <a v-if="segment.kind === 'link'" class="xlink" :href="segment.href" target="_blank" rel="noopener noreferrer" :title="segment.href">{{ segment.host }}</a>
    <template v-else>{{ segment.text }}</template>
  </template>
</template>
