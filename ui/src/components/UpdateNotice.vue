<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import PublicLayout from './PublicLayout.vue';

// A page part could not be loaded because the server was updated (session/updateReload.ts): say so, one button.
const { t } = useI18n();
const reload = () => window.location.reload();
</script>

<template>
  <PublicLayout card="narrow">
    <div role="alert" data-testid="update-notice">
      <h1 tabindex="-1">{{ t('shell.update.failedTitle') }}</h1>
      <p class="sub">{{ t('shell.update.failedText') }}</p>
      <button type="button" class="btn" data-testid="update-notice-reload" @click="reload">{{ t('shell.update.reload') }}</button>
    </div>
  </PublicLayout>
</template>
