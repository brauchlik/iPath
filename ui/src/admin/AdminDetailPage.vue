<script setup lang="ts">
import AppShell from '../components/AppShell.vue';
import NotFoundPage from '../pages/NotFoundPage.vue';

// The frame of an admin detail page (user, group, community, questionnaire): not-found page, app shell, loading and error lines, then the
// page's own crumb, header and AdminDetailTabs in the default slot. `desktopOnly` adds the desktop-only note and the admin page class.
defineProps<{ status: string; error?: string; desktopOnly?: boolean; testid?: string }>();
</script>

<template>
  <NotFoundPage v-if="status === 'notFound'" />
  <AppShell v-else>
    <main class="page-wide" :class="{ adminpage: desktopOnly }" :data-testid="testid">
      <p v-if="desktopOnly" class="deskonly" role="note">{{ $t('admin.desktopOnly') }}</p>
      <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ $t('common.loading') }}</p>
      <div v-else-if="status === 'error' && error" class="note bad" role="alert">{{ error }}</div>
      <slot v-else />
    </main>
  </AppShell>
</template>
