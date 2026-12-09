<script setup lang="ts">
import { computed, onMounted } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { groupSortFromQuery, groupSortToQuery, sortAfterClick, sortGroups, type GroupSort } from '../content/myGroupsSort';
import { groupNewSymbols } from '../content/groupNewSymbols';
import Icon from '../components/Icon.vue';
import { useGroups } from '../content/useGroups';
import { useRowLink } from '../content/useRowLink';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';

// "My groups": the groups used to be a list in the sidebar; they live on this page now, with their case totals and, as symbols without a number, which groups have new cases / new comments (UIMOB3).
const { t, locale } = useI18n();
const me = useSession().me;
const { groups, failed, ensure, refreshCounts } = useGroups();
const route = useRoute();
const router = useRouter();
const rowLink = useRowLink();

// MOBILE-UI3: the home page's community rows lead here with ?community=<id>: only the groups the user is in, of that community. The key lives in the
// address like the other list state. The list is the user's own groups, so a community the user is not in (or an unknown id) shows an empty list.
const communityId = computed(() => (typeof route.query.community === 'string' ? route.query.community : ''));
// Sorted by the column in the address; the default is the name, A to Z.
const order = computed(() => groupSortFromQuery(route.query.sort, route.query.desc));
const shown = computed(() => sortGroups((groups.value ?? []).filter((g) => !communityId.value || g.communityId === communityId.value), order.value, locale.value));
const sortBy = (column: GroupSort) => router.replace({ path: route.path, query: { ...route.query, ...groupSortToQuery(sortAfterClick(order.value, column)) } });
const ariaSort = (column: GroupSort) => (order.value.sort !== column ? 'none' : order.value.desc ? 'descending' : 'ascending');
const arrow = (column: GroupSort) => (order.value.sort !== column ? null : order.value.desc ? 'arrow_drop_down' : 'arrow_drop_up');
const communityName = computed(() => (groups.value ?? []).find((g) => g.communityId === communityId.value)?.communityName
  ?? me.value?.memberships.find((m) => m.communityId === communityId.value)?.name ?? '');
const columns = computed<{ key: GroupSort; label: string; cls?: string }[]>(() => [
  { key: 'name', label: t('admin.group.one') },
  { key: 'community', label: t('admin.communityLabel'), cls: 'hide-phone' },
  { key: 'role', label: t('shell.myGroups.role'), cls: 'hide-phone' },
  { key: 'cases', label: t('shell.myGroups.cases'), cls: 'nowrap-num' },
]);
const clearCommunity = () => router.replace({ path: route.path, query: { ...route.query, community: undefined } });

// The shared list is loaded once per sign-in and kept right by the live stream; opening the page takes the server's answer once more (without
// blanking the list), so a group made or joined while no event reached this tab (stream down, reconnecting, an event the server cannot name)
// is not missing until a reload (LIVE2).
onMounted(() => {
  if (!me.value) return;
  const loaded = groups.value !== null;
  void ensure(me.value.account.id);
  if (loaded) void refreshCounts();
});
</script>

<template>
  <AppShell>
    <main class="page-wide">
      <h1 tabindex="-1">{{ t('shell.nav.myGroups') }}</h1>
      <p v-if="failed" class="note bad" role="alert">{{ t('shell.nav.groupsFailed') }}</p>
      <p v-else-if="groups === null" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <p v-else-if="groups.length === 0" class="empty" data-testid="groups-empty">{{ t('shell.nav.noGroups') }}</p>
      <template v-else>
        <p v-if="communityId" class="comm-filter" data-testid="groups-community-filter">
          <span>{{ t('shell.myGroups.inCommunity', { name: communityName || '…' }) }}</span>
          <button type="button" class="chip" data-testid="groups-community-clear" @click="clearCommunity">{{ t('shell.myGroups.showAll') }}</button>
        </p>
        <p v-if="shown.length === 0" class="empty" data-testid="groups-community-empty">{{ t('shell.myGroups.noneInCommunity') }}</p>
      </template>
      <table v-if="shown.length > 0" class="admintable" data-testid="my-groups-table">
        <thead>
          <tr>
            <th v-for="c in columns" :key="c.key" scope="col" :class="c.cls" :aria-sort="ariaSort(c.key)">
              <button type="button" class="sortbtn" :data-testid="`sort-${c.key}`" @click="sortBy(c.key)">
                {{ c.label }} <Icon v-if="arrow(c.key)" :name="arrow(c.key)!" size="18" />
              </button>
            </th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="group in shown" :key="group.id" :data-group="group.id" v-bind="rowLink(`/groups/${group.id}`)">
            <td>
              <RouterLink class="link" :to="`/groups/${group.id}`">{{ group.name }}</RouterLink>
              <span v-if="groupNewSymbols(group).cases" class="gsym" role="img" :title="t('shell.nav.newCases')" :aria-label="t('shell.nav.newCases')" data-testid="group-new-cases"><Icon name="new_releases" size="18" /></span>
              <span v-if="groupNewSymbols(group).comments" class="gsym" role="img" :title="t('shell.nav.newComments')" :aria-label="t('shell.nav.newComments')" data-testid="group-new-comments"><Icon name="comment" size="18" /></span>
            </td>
            <td class="hide-phone">{{ group.communityName }}</td>
            <td class="hide-phone">
              <span v-if="group.access.isModerator" class="bd imp">{{ t('admin.group.moderator') }}</span>
              <span v-if="group.access.canManage && !group.access.isModerator" class="bd adm">{{ t('admin.group.manager') }}</span>
            </td>
            <td class="nowrap-num" data-testid="total-count">{{ group.totalCount }}</td>
          </tr>
        </tbody>
      </table>
      <p v-if="shown.length > 0" class="hint gleg" data-testid="groups-legend">
        <span class="gsym"><Icon name="new_releases" size="18" /></span>{{ t('shell.myGroups.legendCases') }}
        <span class="gsym"><Icon name="comment" size="18" /></span>{{ t('shell.myGroups.legendComments') }}
      </p>
    </main>
  </AppShell>
</template>

<style scoped>
.gsym { display: inline-flex; vertical-align: middle; margin-left: 8px; color: var(--accent); }
.gleg { margin: 10px 0 0; color: var(--text-3); font-size: 12.5px; display: flex; flex-wrap: wrap; align-items: center; gap: 4px 6px; }
.gleg .gsym { margin-left: 0; }
.gleg .gsym:not(:first-child) { margin-left: 12px; }
</style>
