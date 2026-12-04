<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { listAdminPages, type ContentPage } from '../api/news';
import AdminCrumb from '../admin/AdminCrumb.vue';
import AdminDetailHeader from '../admin/AdminDetailHeader.vue';
import AdminDetailPage from '../admin/AdminDetailPage.vue';
import AdminDetailTabs from '../admin/AdminDetailTabs.vue';
import ContentFrontTab from '../admin/ContentFrontTab.vue';
import ContentNewsTab from '../admin/ContentNewsTab.vue';
import ContentPagesTab from '../admin/ContentPagesTab.vue';
import ContentTermsTab from '../admin/ContentTermsTab.vue';

// Administration > Content (mockup 20, on the anatomy of mockup 15): the texts admins write for users, one card with four tabs: News, Front
// page, Pages, Terms of use. System admins only (the router hides it from everyone else and the server refuses every call).
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const pages = ref<ContentPage[]>([]);
const status = ref<'loading' | 'ready' | 'error'>('loading');
const tabs = computed(() => [
  { key: 'news', label: t('content.tab.news') },
  { key: 'front', label: t('content.tab.front') },
  { key: 'pages', label: t('content.tab.pages') },
  { key: 'terms', label: t('content.tab.terms') },
]);
const activeTab = computed(() => {
  const asked = typeof route.params.tab === 'string' ? route.params.tab : '';
  return tabs.value.find((tab) => tab.key === asked)?.key ?? 'news';
});
const crumbs = computed(() => [{ label: t('admin.title'), to: '/admin' }, { label: t('content.title') }]);
const front = computed(() => pages.value.find((p) => p.name === 'front') ?? null);

const goTab = (key: string) => router.push(`/admin/content/${key}`);

async function reload() {
  const result = await listAdminPages();
  if (result.ok) pages.value = result.data;
  status.value = result.ok ? 'ready' : 'error';
}

onMounted(reload);
</script>

<template>
  <AdminDetailPage :status="status" :error="t('common.error.generic')" desktop-only testid="admin-content">
    <AdminCrumb :items="crumbs" />
    <AdminDetailTabs :tabs="tabs" :active="activeTab" :wide="['news', 'front', 'pages', 'terms']" testid="admin-content" @change="goTab">
      <template #head>
        <AdminDetailHeader :title="t('content.title')" testid="admin-content">
          <template #sub>{{ t('content.subtitle') }}</template>
        </AdminDetailHeader>
      </template>
      <template #tab-news><ContentNewsTab /></template>
      <template #tab-front><ContentFrontTab :page="front" @saved="reload" /></template>
      <template #tab-pages><ContentPagesTab :pages="pages" @changed="reload" /></template>
      <template #tab-terms><ContentTermsTab /></template>
    </AdminDetailTabs>
  </AdminDetailPage>
</template>
