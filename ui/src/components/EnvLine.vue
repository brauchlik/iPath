<script setup lang="ts">
import { useEnvText } from '../session/useEnvText';

// ENV1: the small muted "<environment name> · v<version>" line of the footers and of the end of the signed-in pages.
const text = useEnvText();
</script>

<template>
  <span v-if="text" class="envline" data-testid="env-line">{{ text }}</span>
</template>

<style scoped>
.envline { color: var(--text-3); font-size: 12.5px; }
</style>
