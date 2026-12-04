<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { newVersionAvailable, useSystemStatus } from '../session/useSystemStatus';

// The server serves another build than the one this page runs (it was updated): one thin bar with a Reload button.
const { t } = useI18n();
const status = useSystemStatus();
const show = computed(() => newVersionAvailable(status.value.uiBuild, __APP_BUILD__));
const reload = () => window.location.reload();
</script>

<template>
  <div v-if="show" class="upb" role="status" data-testid="update-bar">
    <span>{{ t('shell.update.available') }}</span>
    <button type="button" class="btn ghost" data-testid="update-bar-reload" @click="reload">{{ t('shell.update.reload') }}</button>
  </div>
</template>

<style scoped>
.upb { position: sticky; top: 0; z-index: 61; display: flex; gap: 12px; align-items: center; justify-content: center; padding: 4px 16px; background: var(--accent-soft, var(--warn-soft)); border-bottom: 1px solid var(--line, var(--warn)); font-size: 13.5px; }
.upb span { flex: none; }
.upb button.btn { flex: none; width: auto; min-width: 0; padding: 2px 12px; }
</style>
