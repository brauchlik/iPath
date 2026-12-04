<script setup lang="ts">
import { useI18n } from 'vue-i18n';

// What the viewer's stage shows while there is no picture (MOB7): a calm ring while the first tiles come (its words are announced by the viewer's own
// live region, which already exists when the text changes), or a short plain text with a "Try again" button when the file cannot be opened. Nothing technical on screen.
defineProps<{ state: 'loading' | 'failed' }>();
const emit = defineEmits<{ retry: [] }>();
const { t } = useI18n();
</script>

<template>
  <div v-if="state === 'failed'" class="osdfail" role="alert" data-testid="viewer-failed">
    <p class="note bad">{{ t('shell.viewer.failed') }}</p>
    <button type="button" class="osdretry" data-testid="viewer-retry" @click="emit('retry')">{{ t('shell.retry') }}</button>
  </div>
  <div v-else class="osdwait" aria-hidden="true" data-testid="viewer-loading">
    <span class="osdspin" />
  </div>
</template>
