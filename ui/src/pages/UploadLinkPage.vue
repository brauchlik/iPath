<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';
import PublicLayout from '../components/PublicLayout.vue';

// UPLINK1: what an upload link for the slide converter is (https://<server>/upload#<ticket>). Static text only: it never reads the part after #
// (the browser does not send it, main.ts removes it from the address bar before the router starts), loads nothing from outside and calls no API.
const { t } = useI18n();
const me = useSession().me;
</script>

<template>
  <AppShell v-if="me">
    <main class="page-wide upage" data-testid="upload-link-page">
      <h1 tabindex="-1">{{ t('uplink.page.title') }}</h1>
      <p class="sub">{{ t('uplink.page.intro') }}</p>
      <p>{{ t('uplink.page.what') }}</p>
      <p>{{ t('uplink.page.use') }}</p>
      <p>{{ t('uplink.page.limits') }}</p>
      <p>{{ t('uplink.page.revoke') }}</p>
    </main>
  </AppShell>
  <PublicLayout v-else card="wide">
    <div class="upage" data-testid="upload-link-page">
      <h1 tabindex="-1">{{ t('uplink.page.title') }}</h1>
      <p class="sub">{{ t('uplink.page.intro') }}</p>
      <p>{{ t('uplink.page.what') }}</p>
      <p>{{ t('uplink.page.use') }}</p>
      <p>{{ t('uplink.page.limits') }}</p>
      <p>{{ t('uplink.page.revoke') }}</p>
    </div>
  </PublicLayout>
</template>

<style scoped>
.upage { max-width: 720px; }
</style>
