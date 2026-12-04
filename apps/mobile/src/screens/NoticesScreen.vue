<script setup lang="ts">
import { onMounted } from 'vue';
import { useI18n } from 'vue-i18n';
// The repository's THIRD-PARTY-NOTICES.md, the single source of the licence texts, read at build time into this screen's own chunk (no copy is checked in, no request
// at run time, so it opens offline). It is shown as plain wrapped text. SQLCipher's licence asks for its attribution to be in a place the user can reach.
import notices from '../../../../THIRD-PARTY-NOTICES.md?raw';

const { t } = useI18n();
// The router keeps the scroll position of the settings screen (the entry sits low on it); the licences start at the top.
onMounted(() => window.scrollTo(0, 0));
</script>

<template>
  <main class="m-page" data-testid="notices-screen">
    <h1 class="m-title">{{ t('mobile.notices.title') }}</h1>
    <p class="sub">{{ t('mobile.notices.intro') }}</p>
    <pre class="m-notices" data-testid="notices-text">{{ notices }}</pre>
  </main>
</template>
