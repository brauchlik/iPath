<script setup lang="ts">
import { useSession } from '../session/useSession';
import { isSystemAdmin } from '../session/adminRoles';
import AppShell from '../components/AppShell.vue';
import NewsList from '../components/NewsList.vue';
import PublicLayout from '../components/PublicLayout.vue';

// "All news" (CT1): the whole list, whatever the caller may see (the server filters). Signed in it sits in the app frame.
const me = useSession().me;
</script>

<template>
  <AppShell v-if="me">
    <main class="page-wide cpage" data-testid="news-page"><NewsList :admin="isSystemAdmin(me)" /></main>
  </AppShell>
  <PublicLayout v-else card="wide" footer>
    <div class="cpage" data-testid="news-page"><NewsList /></div>
  </PublicLayout>
</template>
