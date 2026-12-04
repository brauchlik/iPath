<script setup lang="ts">
import Icon from './Icon.vue';

// The plain file icon of a tile, the strip and the file view.
defineProps<{ compact?: boolean }>();
</script>

<template>
  <Icon class="fileicon" :class="{ compact }" name="description" data-testid="file-icon" />
</template>
