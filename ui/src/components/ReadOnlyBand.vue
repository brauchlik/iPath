<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { useSystemStatus } from '../session/useSystemStatus';

// Mockup 18: "Message in the band: shown at the top of every page while read-only mode is on." The server refuses the writes (503); this
// only says why. The admin's own words, as typed; the default sentence is ours and in the reader's language.
const { t } = useI18n();
const status = useSystemStatus();
</script>

<template>
  <div v-if="status.readOnly" class="rob" role="status" data-testid="readonly-band">
    <b>{{ t('shell.readOnly.label') }}</b>
    <span data-testid="readonly-message">{{ status.readOnlyMessage ?? t('shell.readOnly.default') }}</span>
  </div>
</template>

<style scoped>
.rob { position: sticky; top: 0; z-index: 60; display: flex; gap: 10px; align-items: baseline; justify-content: center; padding: 7px 16px; background: var(--warn-soft); color: var(--warn); border-bottom: 1px solid var(--warn); font-size: 13.5px; text-align: center; }
.rob b { font-weight: 700; }
</style>
