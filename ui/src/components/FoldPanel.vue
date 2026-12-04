<script setup lang="ts">
import { ref, watch } from 'vue';
import Icon from './Icon.vue';

// REVIEW3 (R15, R16): one expandable panel of a long settings page, a native <details>. `open` is only the starting state (the first panel);
// the open or closed state is not remembered. `attention` (a validation error or a changed value inside) opens the panel by itself, and a
// panel the person closed again stays closed until the next change of `attention`. The content stays in the page while closed, so nothing
// typed in a closed panel is lost: the page's one Save sends it all.
const props = defineProps<{ title: string; open?: boolean; attention?: boolean }>();
const details = ref<HTMLDetailsElement | null>(null);
const startOpen = props.open === true || props.attention === true;
watch(() => props.attention, (now) => {
  if (now && details.value) details.value.open = true;
});
</script>

<template>
  <details ref="details" class="setfold" :open="startOpen" data-testid="fold-panel">
    <summary class="foldhead" data-testid="fold-summary">
      <Icon class="foldchev" name="chevron_right" size="20" />
      <span class="foldtitle">{{ title }}</span>
    </summary>
    <div class="foldbody"><slot /></div>
  </details>
</template>
