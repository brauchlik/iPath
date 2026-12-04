<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import AppShell from '../components/AppShell.vue';
import DevApplications from '../dev/DevApplications.vue';
import DevGroups from '../dev/DevGroups.vue';
import DevLegacyImport from '../dev/DevLegacyImport.vue';
import DevMailQueue from '../dev/DevMailQueue.vue';
import DevUsers from '../dev/DevUsers.vue';

// The maintainer's playground (U1.1): the route is for the Developer role only (router.ts); every section shows the server's refusal.
const { t } = useI18n();
</script>

<template>
  <AppShell>
    <main class="dev">
      <h1 tabindex="-1">{{ t('dev.title') }}</h1>
      <p class="sub">{{ t('dev.intro') }}</p>
      <p class="sub"><RouterLink class="link" to="/dev/design" data-testid="design-link">Design catalog</RouterLink></p>
      <DevApplications />
      <DevUsers />
      <DevGroups />
      <DevLegacyImport />
      <DevMailQueue />
    </main>
  </AppShell>
</template>
