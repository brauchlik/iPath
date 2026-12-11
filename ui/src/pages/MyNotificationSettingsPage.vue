<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { getGroupSubscriptions } from '../api/notifications';
import type { GroupSubscription } from '../api/types';
import { filterKind, mailOn, sourceKeys } from '../notifications/subscriptionText';
import AppShell from '../components/AppShell.vue';
import Icon from '../components/Icon.vue';
import NotificationFilterBlock from '../components/NotificationFilterBlock.vue';
import SubscriptionDialog from '../components/SubscriptionDialog.vue';

// NOTIF1: "My notification settings": all my groups in one table, the same dialog per row. The server answers the whole list in one call (my groups
// are few), so there is nothing to page. NOTIFUI1: above the table, the section "For all my groups" (the defaults; it was on the profile page).
// The link /my/notification-settings#notif-defaults scrolls to it.
// NOTIFUI2: two tabs under the title, "For all my groups" (#notif-defaults, the default) and "Per group" (#notif-groups). The tab lives in the hash;
// a click replaces it. Both panels stay mounted (v-show), so an unsaved edit in the defaults survives a look at the table.
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const tabs = [
  { key: 'defaults', hash: '#notif-defaults', label: 'notif.tab.defaults' },
  { key: 'groups', hash: '#notif-groups', label: 'notif.tab.groups' },
] as const;
type TabKey = (typeof tabs)[number]['key'];
const active = computed<TabKey>(() => (route.hash === '#notif-groups' ? 'groups' : 'defaults'));
let byClick = false;

function open(key: TabKey) {
  const tab = tabs.find((x) => x.key === key)!;
  if (route.hash === tab.hash) return;
  byClick = true;
  void router.replace({ path: route.path, query: route.query, hash: tab.hash });
}
function onKey(event: KeyboardEvent, index: number) {
  const next = event.key === 'ArrowRight' ? (index + 1) % tabs.length : event.key === 'ArrowLeft' ? (index + tabs.length - 1) % tabs.length : event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : -1;
  if (next < 0) return;
  event.preventDefault();
  open(tabs[next]!.key);
  document.getElementById(`notif-tab-${tabs[next]!.key}`)?.focus();
}
const items = ref<GroupSubscription[] | null>(null);
const failed = ref(false);
const editing = ref<GroupSubscription | null>(null);

async function load() {
  const result = await getGroupSubscriptions();
  failed.value = !result.ok;
  if (result.ok) items.value = result.data;
}

const sourceName = (key: ReturnType<typeof sourceKeys>[number]) =>
  key === 'newCase' ? t('notif.short.newCase') : key === 'commentOnAnyCase' ? t('notif.short.commentOnAnyCase') : t('notif.short.commentOnMyCase');
const sourcesText = (item: GroupSubscription) => {
  const keys = sourceKeys(item.sources);
  return keys.length > 0 ? keys.map(sourceName).join(', ') : t('notif.short.none');
};
const filterText = (item: GroupSubscription) => {
  const kind = filterKind(item);
  return kind === 'own' ? t('notif.filter.own', { n: item.filterCodes.length + item.caseTypes.length }) : kind === 'default' ? t('notif.filter.default') : t('notif.filter.none');
};
const summaryText = (item: GroupSubscription) => (item.dailySummary ? t('notif.yes') : t('notif.no'));
// NOTIF3: the e-mail channel is its own column (the "tell me about" column is the app, the bell).
const mailText = (item: GroupSubscription) => (mailOn(item) ? t('notif.yes') : t('notif.no'));
// The phone shows the group name and one line: sources · e-mail · filter · summary.
const line = (item: GroupSubscription) => `${sourcesText(item)} · ${t('notif.short.mail')} ${mailText(item)} · ${filterText(item)} · ${t('notif.summaryShort')} ${summaryText(item)}`;
const rows = computed(() => items.value ?? []);

onMounted(load);
watch(() => route.hash, async (hash) => {
  const click = byClick;
  byClick = false;
  if (hash !== '#notif-defaults' || click) return;
  await nextTick();
  document.getElementById('notif-defaults')?.scrollIntoView?.({ block: 'start' });
}, { immediate: true, flush: 'post' });
</script>

<template>
  <AppShell>
    <main class="page-wide">
      <h1 tabindex="-1">{{ t('notif.page.title') }}</h1>
      <div class="admintabs" role="tablist" data-testid="notif-tabs">
        <button
          v-for="(tab, index) in tabs" :id="`notif-tab-${tab.key}`" :key="tab.key" type="button" role="tab" :aria-selected="active === tab.key"
          :aria-controls="`notif-panel-${tab.key}`" :tabindex="active === tab.key ? 0 : -1" :data-testid="`notif-tab-${tab.key}`" @click="open(tab.key)" @keydown="onKey($event, index)"
        >
          {{ t(tab.label) }}
        </button>
      </div>
      <div v-show="active === 'defaults'" id="notif-panel-defaults" role="tabpanel" aria-labelledby="notif-tab-defaults" data-testid="notif-panel-defaults">
        <NotificationFilterBlock />
      </div>
      <div v-show="active === 'groups'" id="notif-panel-groups" role="tabpanel" aria-labelledby="notif-tab-groups" data-testid="notif-panel-groups">
        <p class="sub">{{ t('notif.page.intro') }}</p>
        <p v-if="failed" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
        <p v-else-if="items === null" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
        <p v-else-if="rows.length === 0" class="empty" data-testid="notif-empty">{{ t('shell.nav.noGroups') }}</p>
        <table v-else class="admintable" data-testid="notif-settings-table">
          <thead>
            <tr>
              <th scope="col">{{ t('admin.group.one') }}</th>
              <th scope="col" class="hide-phone">{{ t('admin.communityLabel') }}</th>
              <th scope="col" class="hide-phone">{{ t('notif.sources') }} ({{ t('notif.channel.app') }})</th>
              <th scope="col" class="hide-phone">{{ t('notif.short.mail') }}</th>
              <th scope="col" class="hide-phone">{{ t('notif.bodySite') }}</th>
              <th scope="col" class="hide-phone">{{ t('notif.summaryShort') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="item in rows" :key="item.groupId" class="rowlink" :data-group="item.groupId" tabindex="0" @click="editing = item" @keydown.enter="editing = item">
              <td>
                <Icon name="notifications" size="18" /> {{ item.groupName }}
                <div class="phone-line sub">{{ line(item) }}</div>
              </td>
              <td class="hide-phone">{{ item.communityName }}</td>
              <td class="hide-phone">{{ sourcesText(item) }}</td>
              <td class="hide-phone" data-testid="notif-mail-cell">{{ mailText(item) }}</td>
              <td class="hide-phone" data-testid="notif-filter-cell">{{ filterText(item) }}</td>
              <td class="hide-phone">{{ summaryText(item) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <SubscriptionDialog v-if="editing" :group-id="editing.groupId" :group-name="editing.groupName" @close="editing = null" @saved="load" />
    </main>
  </AppShell>
</template>

<style scoped>
@media (max-width: 760px) { .admintabs button { padding: 8px 10px; white-space: nowrap; } }
.rowlink { cursor: pointer; }
.rowlink:hover { background: var(--surface-2); }
.phone-line { display: none; font-size: 12.5px; }
@media (max-width: 760px) { .phone-line { display: block; } }
</style>
