<script setup lang="ts">
import { ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import { getContentPage, type PublicPage } from '../api/news';
import AppShell from '../components/AppShell.vue';
import ContentBody from '../components/ContentBody.vue';
import PublicLayout from '../components/PublicLayout.vue';
import { useSession } from '../session/useSession';

// A named page of the site, /p/<name> (CT1): imprint, privacy, about and so on, written by the admins in Markdown. Public; signed in it sits
// in the app frame, signed out in the public one. A missing or invalid name is the ordinary "not found".
const route = useRoute();
const me = useSession().me;
const page = ref<PublicPage | null>(null);
const status = ref<'loading' | 'ready' | 'missing' | 'error'>('loading');

// The name of rule P1 (lower case, digits, single hyphens); anything else, ".." included, is not asked for.
const pageName = /^[a-z0-9]+(-[a-z0-9]+)*$/;

async function load(raw: string) {
  const name = raw.trim().toLowerCase();
  if (name.length > 40 || !pageName.test(name)) {
    page.value = null;
    status.value = 'missing';
    return;
  }

  status.value = 'loading';
  const result = await getContentPage(name);
  page.value = result.ok ? result.data : null;
  status.value = result.ok ? 'ready' : result.status === 404 ? 'missing' : 'error';
}

watch(() => route.params.name, (name) => load(String(name ?? '')), { immediate: true });
</script>

<template>
  <AppShell v-if="me">
    <main class="page-wide cpage" data-testid="content-page"><ContentBody :status="status" :page="page" /></main>
  </AppShell>
  <PublicLayout v-else card="wide" footer>
    <div class="cpage" data-testid="content-page"><ContentBody :status="status" :page="page" /></div>
  </PublicLayout>
</template>
