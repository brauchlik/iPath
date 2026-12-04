<script setup lang="ts">
import { useI18n } from 'vue-i18n';

// The maintainer's finding 7: calm and intentional, for images whose original is not stored (some legacy images for good). The
// same colours and icon as the server's placeholder PNG (MagickImagePlaceholder).
// `reason`: a short line for the app's test builds (MOB7B), never set in the web UI or a production build.
defineProps<{ compact?: boolean; reason?: string | null }>();
const { t } = useI18n();
</script>

<template>
  <span class="unavail" :class="{ compact }" data-testid="image-unavailable">
    <svg class="unavail-ic" viewBox="0 0 68 52" aria-hidden="true">
      <rect x="2" y="2" width="64" height="48" rx="6" fill="none" stroke="currentColor" stroke-width="4" />
      <path d="M10 44 L26 22 L38 35 L46 27 L58 44 Z" fill="currentColor" />
      <circle cx="50" cy="14" r="6" fill="currentColor" />
    </svg>
    <span class="unavail-tx">{{ t('shell.case.imageUnavailable') }}</span>
    <span v-if="reason" class="unavail-why" data-testid="image-unavailable-reason">{{ reason }}</span>
  </span>
</template>
