<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { listAdminGroups, listCommunities, type AdminCommunity, type AdminGroupRow, type GridRequest } from '../api/admin';
import AdminListPage from '../admin/AdminListPage.vue';
import type { GridHandle } from '../admin/gridHandle';

// Groups: ONE scoped call (GET /api/admin/groups): a system admin sees all groups, a community admin the groups of their communities,
// a moderator the groups they moderate. Communities are fetched once, for the filter; "New group" opens the new-group page with the filtered community chosen.
const { t } = useI18n();
const communities = ref<AdminCommunity[]>([]);
const page = ref<GridHandle | null>(null);
const community = ref('');
const columns = computed(() => [
  { key: 'name', label: t('admin.name'), sortable: true },
  { key: 'community', label: t('admin.communityLabel'), sortable: true, hidePhone: true },
  { key: 'mode', label: t('admin.group.mode'), sortable: true, hidePhone: true },
  { key: 'members', label: t('admin.members'), sortable: true, hidePhone: true },
  { key: 'moderators', label: t('admin.group.moderators'), sortable: true, hidePhone: true },
]);
// The list rows carry the column keys of the sort whitelist; the cells read the real fields.
type Row = AdminGroupRow & { community?: string; mode?: string; members?: number; moderators?: number };

async function load(request: GridRequest) {
  const result = await listAdminGroups(request);
  if (!result.ok) return { ok: false as const };
  return { ok: true as const, items: result.data.items as Row[], total: result.data.totalCount };
}

onMounted(async () => {
  const list = await listCommunities();
  if (list.ok) {
    communities.value = list.data;
  }

  community.value = new URLSearchParams(window.location.search).get('x') ?? '';
});
</script>

<template>
  <AdminListPage
    ref="page" :title="t('admin.groups')" :columns="columns" :load="load" testid="admin-groups" default-sort="name"
    :row-link="(g) => `/admin/groups/${g.id}`"
  >
    <template #cell-name="{ row }">{{ row.name }}<small class="pline">{{ row.communityName }} · {{ t('admin.phone.members', row.memberCount) }}</small></template>
    <template #cell-community="{ row }">{{ row.communityName }}</template>
    <template #cell-mode="{ row }">{{ row.membershipMode === 'Own' ? t('admin.group.own') : t('admin.group.inherit') }}</template>
    <template #cell-members="{ row }">{{ row.memberCount }}</template>
    <template #cell-moderators="{ row }">{{ row.moderatorCount }}</template>
    <template #actions>
      <RouterLink v-if="communities.length" class="abtn adm" :to="{ path: '/admin/groups/new', query: community ? { community } : {} }" data-testid="new-group">{{ t('admin.group.new') }}</RouterLink>
    </template>
    <template #filters>
      <select v-model="community" :aria-label="t('admin.communityLabel')" data-testid="groups-community" @change="page?.setExtra(community)">
        <option value="">{{ t('admin.allCommunities') }}</option>
        <option v-for="c in communities" :key="c.id" :value="c.id">{{ c.name }}</option>
      </select>
    </template>
  </AdminListPage>
</template>
