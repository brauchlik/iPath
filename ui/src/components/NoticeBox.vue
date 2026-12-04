<script setup lang="ts">
import { ref } from 'vue';

defineProps<{ visible: boolean; tone?: 'bad' | 'ok' | 'warn' | 'info' }>();
const box = ref<HTMLElement | null>(null);

defineExpose({ focus: () => box.value?.focus() });
</script>

<template>
  <!-- The live region exists before its content, so screen readers announce what appears in it. -->
  <div aria-live="assertive" aria-atomic="true">
    <div v-if="visible" ref="box" class="note" :class="tone === 'info' ? '' : tone ?? 'bad'" tabindex="-1" data-testid="notice">
      <div class="body"><slot /></div>
    </div>
  </div>
</template>
