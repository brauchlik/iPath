<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getUserCounts, listCommunities, searchUsers, type AdminCommunity, type AdminUser, type GridRequest } from '../api/admin';
import AdminListPage from '../admin/AdminListPage.vue';
import { formatDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import type { GridHandle } from '../admin/gridHandle';

// Users: the list of the Blazor admin (UserAdminIndexPage) in the mockup-13 look: chips with counts, a community filter, sortable headers.
const { t, locale } = useI18n();
const communities = ref<AdminCommunity[]>([]);
const community = ref('');
const page = ref<GridHandle | null>(null);
const chips = computed(() => [
  { key: 'all', label: t('admin.chip.all') },
  { key: 'pending', label: t('admin.chip.pending') },
  { key: 'active', label: t('admin.chip.active') },
  { key: 'locked', label: t('admin.chip.locked') },
  { key: 'banned', label: t('admin.chip.banned') },
  { key: 'notConfirmed', label: t('admin.chip.notConfirmed') },
  { key: 'imported', label: t('admin.chip.imported') },
  { key: 'admin', label: t('admin.chip.admin') },
]);
const columns = computed(() => [
  { key: 'name', label: t('admin.user.name'), sortable: true },
  { key: 'userName', label: t('admin.user.userName'), sortable: true, hidePhone: true },
  { key: 'organisation', label: t('admin.user.institution'), hidePhone: true },
  { key: 'status', label: t('admin.user.status'), sortable: true, cls: 'phone-chip' },
  { key: 'groups', label: t('admin.groups'), hidePhone: true },
  // REG1: newest first is one click on this header (and the link of the alert mail opens that way).
  { key: 'created', label: t('admin.user.created'), sortable: true, hidePhone: true },
]);

const nameOf = (u: AdminUser) => [u.firstName, u.familyName].filter(Boolean).join(' ') || u.userName;
const initialsOf = (u: AdminUser) => ((u.firstName?.[0] ?? '') + (u.familyName?.[0] ?? '') || u.userName.slice(0, 2)).toUpperCase();

async function load(request: GridRequest) {
  const result = await searchUsers(request);
  if (!result.ok) return { ok: false as const };
  return { ok: true as const, items: result.data.items, total: result.data.totalCount };
}

function pickCommunity() {
  page.value?.setExtra(community.value);
}

async function loadCounts(request: GridRequest) {
  const result = await getUserCounts(request);
  return result.ok ? { ...result.data } : null;
}

onMounted(async () => {
  const list = await listCommunities();
  if (list.ok) communities.value = list.data;
  community.value = new URLSearchParams(window.location.search).get('x') ?? '';
});
</script>

<template>
  <AdminListPage
    ref="page" :title="t('admin.users')" :columns="columns" :chips="chips" :load="load" :load-counts="loadCounts" testid="admin-users" default-sort="name"
    :search-placeholder="t('admin.user.searchHint')" :row-link="(u) => `/admin/users/${u.id}`"
  >
    <template #cell-name="{ row }">
      <span class="u"><span class="av2" aria-hidden="true">{{ initialsOf(row) }}</span><span>{{ nameOf(row) }}<small>{{ row.email }}</small></span></span>
    </template>
    <template #cell-status="{ row }">
      <span class="bd" :class="row.status === 'Banned' ? 'ban' : row.lockedByAdmin ? 'lock' : 'ok'">
        {{ row.status === 'Banned' ? t('admin.user.banned') : row.lockedByAdmin ? t('admin.user.locked') : t('admin.user.active') }}
      </span>
      <span v-if="!row.emailConfirmed" class="bd lock">{{ t('admin.user.unconfirmed') }}</span>
      <span v-if="row.roles.includes('Admin')" class="bd adm hide-phone">Admin</span>
      <span v-if="row.imported" class="bd imp hide-phone">{{ t('admin.chip.imported') }}</span>
      <span v-if="row.pendingRegistration" class="bd lock" data-testid="pending-registration">{{ t('admin.user.pendingRegistration') }}</span>
    </template>
    <template #cell-organisation="{ row }">{{ row.organisation || '—' }}</template>
    <template #cell-groups="{ row }">{{ row.groups }}</template>
    <template #cell-created="{ row }">{{ row.createdOn ? formatDate(row.createdOn, locale as Locale) : '—' }}</template>
    <template #filters>
      <select v-model="community" :aria-label="t('admin.communityLabel')" data-testid="users-community" @change="pickCommunity">
        <option value="">{{ t('admin.allCommunities') }}</option>
        <option v-for="c in communities" :key="c.id" :value="c.id">{{ c.name }}</option>
      </select>
    </template>
  </AdminListPage>
</template>
