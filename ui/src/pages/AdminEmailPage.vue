<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { getMailSettings, type MailSettings } from '../api/mail';
import AdminCrumb from '../admin/AdminCrumb.vue';
import AdminDetailHeader from '../admin/AdminDetailHeader.vue';
import AdminDetailPage from '../admin/AdminDetailPage.vue';
import AdminDetailTabs from '../admin/AdminDetailTabs.vue';
import EmailSendingTab from '../admin/EmailSendingTab.vue';
import EmailSettingsTab from '../admin/EmailSettingsTab.vue';
import TwoFactorGate from '../components/TwoFactorGate.vue';
import { isAnyAdmin } from '../session/adminRoles';
import { useSession } from '../session/useSession';

// Administration › Email (mockup 19; E1 builds the Sending and Settings tabs, not Import). System admins only: the server decides every call.
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const me = useSession().me;
const settings = ref<MailSettings | null>(null);
const status = ref<'loading' | 'ready' | 'error'>('loading');
const tabs = computed(() => [
  { key: 'sending', label: t('admin.email.tab.sending') },
  { key: 'settings', label: t('admin.email.tab.settings') },
]);
const activeTab = computed(() => {
  const asked = typeof route.params.tab === 'string' ? route.params.tab : '';
  return tabs.value.find((tab) => tab.key === asked)?.key ?? 'sending';
});
const crumbs = computed(() => [{ label: t('admin.title'), to: isAnyAdmin(me.value) ? '/admin' : undefined }, { label: t('admin.email.title') }]);

const goTab = (key: string) => router.push(`/admin/email/${key}`);

async function load() {
  const result = await getMailSettings();
  if (result.ok) {
    settings.value = result.data;
    status.value = 'ready';
  } else {
    status.value = 'error';
  }
}

onMounted(load);
</script>

<template>
  <AdminDetailPage :status="status" :error="t('common.error.generic')" desktop-only testid="admin-email">
    <AdminCrumb :items="crumbs" />
    <AdminDetailTabs :tabs="tabs" :active="activeTab" :wide="['sending', 'settings']" testid="admin-email" @change="goTab">
      <template #head>
        <AdminDetailHeader :title="t('admin.email.title')" testid="admin-email">
          <template #sub>{{ t('admin.email.subtitle') }}</template>
        </AdminDetailHeader>
      </template>
      <template #tab-sending><EmailSendingTab @switched="load" /></template>
      <template #tab-settings><TwoFactorGate><EmailSettingsTab v-if="settings" :settings="settings" @saved="(next: MailSettings) => (settings = next)" /></TwoFactorGate></template>
    </AdminDetailTabs>
  </AdminDetailPage>
</template>
