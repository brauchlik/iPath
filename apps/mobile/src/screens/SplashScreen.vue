<script setup lang="ts">
import { useI18n } from 'vue-i18n';

const { t } = useI18n();
</script>

<template>
  <main class="m-page m-center" aria-busy="true">
    <p class="sub" data-testid="splash">{{ t('common.loading') }}</p>
  </main>
</template>
