<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { getSystemSettings, type SystemSettings } from '../api/system';
import AdminCrumb from '../admin/AdminCrumb.vue';
import AdminDetailHeader from '../admin/AdminDetailHeader.vue';
import AdminDetailPage from '../admin/AdminDetailPage.vue';
import AdminDetailTabs from '../admin/AdminDetailTabs.vue';
import SystemLegacyImagesCard from '../admin/SystemLegacyImagesCard.vue';
import SystemApiTokensTab from '../admin/SystemApiTokensTab.vue';
import SystemEventLogTab from '../admin/SystemEventLogTab.vue';
import SystemLanguagesTab from '../admin/SystemLanguagesTab.vue';
import SystemMailImportTab from '../admin/SystemMailImportTab.vue';
import SystemPushTab from '../admin/SystemPushTab.vue';
import SystemServerTab from '../admin/SystemServerTab.vue';
import SystemSignInTab from '../admin/SystemSignInTab.vue';
import SystemStorageTab from '../admin/SystemStorageTab.vue';
import SystemValueSetsTab from '../admin/SystemValueSetsTab.vue';
import SystemSettingsTab from '../admin/SystemSettingsTab.vue';
import { isAnyAdmin, isSystemAdmin } from '../session/adminRoles';
import { isDeveloper } from '../session/roles';
import { useSession } from '../session/useSession';
import { refreshSystemStatus } from '../session/useSystemStatus';

// Administration › System (mockup 18, on the anatomy of mockup 15): one thing, so one header card with tabs; each tab one card with its own
// Save. Settings and Languages (system admins) are two views of ONE settings object, so they share the version of its read. The event log
// is for system admins and developers, the Server tab for developers only. The server decides every call; this only hides what the caller
// could not use anyway.
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const me = useSession().me;
const settings = ref<SystemSettings | null>(null);
const status = ref<'loading' | 'ready' | 'error'>('loading');
const tabs = computed(() => [
  ...(isSystemAdmin(me.value) ? [{ key: 'settings', label: t('admin.system.tab.settings') }, { key: 'languages', label: t('admin.system.tab.languages') }, { key: 'signin', label: t('admin.system.tab.signIn') }, { key: 'push', label: t('admin.system.tab.push') }] : []),
  { key: 'events', label: t('admin.system.tab.events') },
  { key: 'valuesets', label: t('admin.system.tab.valueSets') },
  ...(isSystemAdmin(me.value) ? [{ key: 'tokens', label: t('admin.system.tab.apiTokens') }] : []),
  ...(isSystemAdmin(me.value) ? [{ key: 'storage', label: t('admin.system.tab.storage') }] : []),
  ...(isSystemAdmin(me.value) ? [{ key: 'mailimport', label: t('admin.system.tab.mailImport') }] : []),
  ...(isDeveloper(me.value) ? [{ key: 'server', label: t('admin.system.tab.server') }] : []),
]);
const activeTab = computed(() => {
  const asked = typeof route.params.tab === 'string' ? route.params.tab : '';
  return tabs.value.find((tab) => tab.key === asked)?.key ?? tabs.value[0]?.key ?? 'events';
});
const crumbs = computed(() => [{ label: t('admin.title'), to: isAnyAdmin(me.value) ? '/admin' : undefined }, { label: t('admin.system.title') }]);

const goTab = (key: string) => router.push(`/admin/system/${key}`);

async function saved(next: SystemSettings) {
  settings.value = next;
  await refreshSystemStatus();
}

onMounted(async () => {
  if (!isSystemAdmin(me.value)) {
    status.value = 'ready';
    return;
  }

  const result = await getSystemSettings();
  if (result.ok) {
    settings.value = result.data;
    status.value = 'ready';
  } else {
    status.value = 'error';
  }
});
</script>

<template>
  <AdminDetailPage :status="status" :error="t('common.error.generic')" desktop-only testid="admin-system">
    <AdminCrumb :items="crumbs" />
    <AdminDetailTabs :tabs="tabs" :active="activeTab" :wide="['settings', 'languages', 'signin', 'push', 'events', 'valuesets', 'tokens', 'storage', 'mailimport', 'server']" testid="admin-system" @change="goTab">
      <template #head>
        <AdminDetailHeader :title="t('admin.system.title')" testid="admin-system">
          <template #sub>{{ t('admin.system.subtitle') }}</template>
        </AdminDetailHeader>
      </template>
      <template #tab-settings>
        <SystemSettingsTab v-if="settings" :settings="settings" @saved="saved" />
        <SystemLegacyImagesCard />
      </template>
      <template #tab-languages><SystemLanguagesTab v-if="settings" :settings="settings" @saved="saved" /></template>
      <template #tab-signin><SystemSignInTab /></template>
      <template #tab-push><SystemPushTab /></template>
      <template #tab-events><SystemEventLogTab /></template>
      <template #tab-valuesets><SystemValueSetsTab /></template>
      <template #tab-tokens><SystemApiTokensTab /></template>
      <template #tab-storage><SystemStorageTab /></template>
      <template #tab-mailimport><SystemMailImportTab /></template>
      <template #tab-server><SystemServerTab /></template>
    </AdminDetailTabs>
  </AdminDetailPage>
</template>
