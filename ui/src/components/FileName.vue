<script setup lang="ts">
import { computed } from 'vue';
import { splitName } from '../content/fileName';

// A file name on one line: the stem shrinks to an ellipsis and the extension stays visible; the whole name is in the DOM (the two parts are
// adjacent text) and in the title (a long press or hover). The parent decides the width.
const props = defineProps<{ name: string }>();
const parts = computed(() => splitName(props.name));
</script>

<template>
  <span class="fname1" :title="name"><span class="fn-stem">{{ parts.stem }}</span><span v-if="parts.ext" class="fn-ext">{{ parts.ext }}</span></span>
</template>
