<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import { getContentPage, type PublicPage } from '../api/news';
import { useSession } from '../session/useSession';
import { useSystemStatus } from '../session/useSystemStatus';
import AppShell from '../components/AppShell.vue';
import InfoBody from '../components/InfoBody.vue';
import PublicLayout from '../components/PublicLayout.vue';

// About and Help (ABOUT1): show the admin page named "about" or "help" (CT1, Admin > Content > Pages) when it exists, else a short default text.
// About also carries the fixed open-source credits. Signed in they sit in the app frame, signed out in the public one.
const route = useRoute();
const me = useSession().me;
const kind = computed<'about' | 'help'>(() => (route.path === '/help' ? 'help' : 'about'));
// S1: the system admin's contact address, shown on Help as the place to ask for help.
const contact = computed(() => (kind.value === 'help' ? useSystemStatus().value.contactAddress : null));
const page = ref<PublicPage | null>(null);
const status = ref<'loading' | 'ready' | 'missing' | 'error'>('loading');

// The route is the same component for both paths, so a move from /about to /help loads the other page. A late answer of the page left is dropped.
let latest = 0;
watch(kind, async (name) => {
  const mine = ++latest;
  status.value = 'loading';
  const result = await getContentPage(name);
  if (mine !== latest) return;
  page.value = result.ok ? result.data : null;
  status.value = result.ok ? 'ready' : result.status === 404 ? 'missing' : 'error';
}, { immediate: true });
</script>

<template>
  <AppShell v-if="me">
    <main class="page-wide"><InfoBody :kind="kind" :status="status" :page="page" :contact="contact" /></main>
  </AppShell>
  <PublicLayout v-else card="wide">
    <InfoBody :kind="kind" :status="status" :page="page" :contact="contact" />
  </PublicLayout>
</template>
