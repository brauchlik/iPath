<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import AppShell from '../components/AppShell.vue';
import PublicLayout from '../components/PublicLayout.vue';
import { useSession } from '../session/useSession';

const { t } = useI18n();
const { me } = useSession();
</script>

<template>
  <AppShell v-if="me">
    <main class="content stack">
      <h1 tabindex="-1">{{ t('common.notFound.title') }}</h1>
      <p class="sub">{{ t('common.notFound.text') }}</p>
      <RouterLink class="btn ghost" to="/">{{ t('common.notFound.home') }}</RouterLink>
    </main>
  </AppShell>
  <PublicLayout v-else card="narrow">
    <h1 tabindex="-1">{{ t('common.notFound.title') }}</h1>
    <p class="sub">{{ t('common.notFound.text') }}</p>
    <RouterLink class="btn ghost" to="/">{{ t('common.notFound.home') }}</RouterLink>
  </PublicLayout>
</template>
