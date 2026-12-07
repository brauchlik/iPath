<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import EnvLine from './EnvLine.vue';

const { t } = useI18n();
</script>

<template>
  <footer class="sitefoot">
    <span>{{ t('common.footer.copyright') }}</span>
    <EnvLine />
    <a class="org" href="https://www.ipathnetwork.org/" target="_blank" rel="noopener">
      {{ t('common.footer.org') }}<span class="sr-only"> {{ t('common.opensInNewTab') }}</span>
    </a>
  </footer>
</template>
