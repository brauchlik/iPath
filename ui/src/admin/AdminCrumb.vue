<script setup lang="ts">
// Mockup 15 (1): Administration › Section (› Item). The last entry is the page itself and has no link.
defineProps<{ items: { label: string; to?: string }[] }>();
</script>

<template>
  <nav class="acrumb" aria-label="Breadcrumb" data-testid="admin-crumb">
    <template v-for="(item, i) in items" :key="i">
      <span v-if="i > 0" aria-hidden="true">›</span>
      <RouterLink v-if="item.to && i < items.length - 1" :to="item.to">{{ item.label }}</RouterLink>
      <b v-else aria-current="page">{{ item.label }}</b>
    </template>
  </nav>
</template>
