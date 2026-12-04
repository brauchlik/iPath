<script setup lang="ts">
// Mockup 15 (4) / 16: the header of one item: the name, the id line below it, the actions on the right. Goes into the "head" slot
// of AdminDetailTabs, so the tabs sit in the same card.
defineProps<{ title: string; testid: string }>();
</script>

<template>
  <div class="dhead">
    <div>
      <h1 tabindex="-1" :data-testid="`${testid}-title`">{{ title }}</h1>
      <div class="sub" :data-testid="`${testid}-sub`"><slot name="sub" /></div>
    </div>
    <span class="grow" />
    <slot name="actions" />
  </div>
</template>
