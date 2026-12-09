<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { getGroup, markGroupRead } from '../api/content';
import { getGroupSubscriptions } from '../api/notifications';
import type { CasePage, GroupDetails, GroupSettingsValues } from '../api/types';
import { resolveActions } from '../content/actions';
import type { LevelMove } from '../content/browse';
import { groupActions } from '../content/groupActions';
import { loadOutcome } from '../content/loadOutcome';
import { draftNotice } from '../content/draftNotice';
import { isStreamOpen } from '../content/liveUpdates';
import { useGroups } from '../content/useGroups';
import { useLevelKeys } from '../content/useLevelKeys';
import { anySourceOn } from '../notifications/subscriptionText';
import { pageTitle } from '../session/pageTitle';
import { isSystemAdmin } from '../session/adminRoles';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';
import CaseList from '../components/CaseList.vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import GroupSettingsPanel from '../components/GroupSettingsPanel.vue';
import MembershipGrid from '../admin/MembershipGrid.vue';
import ModalDialog from '../components/ModalDialog.vue';
import SubscriptionDialog from '../components/SubscriptionDialog.vue';
import PersonName from '../components/PersonName.vue';
import WindowBlock from '../components/WindowBlock.vue';
import NotFoundPage from './NotFoundPage.vue';
import Icon from '../components/Icon.vue';

const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const session = useSession();
const { activeGroupId, groups, refreshCounts } = useGroups();

const bellLabel = computed(() => `${t('notif.dialog.open')}: ${t(bellOn.value ? 'notif.bell.on' : 'notif.bell.off')}`);
const groupId = computed(() => String(route.params.groupId));
const status = ref<'loading' | 'ready' | 'notFound' | 'error'>('loading');
const errorKey = ref('');
const group = ref<GroupDetails | null>(null);
const unreadCount = ref(0);
const block = ref<InstanceType<typeof WindowBlock> | null>(null);
const list = ref<InstanceType<typeof CaseList> | null>(null);
const infoOpen = ref(false);
const dialog = ref<'settings' | 'members' | 'markRead' | 'notifications' | null>(null);
// ?case=: the case the case page's Up came back from, highlighted and focused.
const highlight = computed(() => (typeof route.query.case === 'string' ? route.query.case : null));
const notice = ref<{ caseId: string } | null>(null);
// GRPBELL1: does the person get anything for this group (any source, any channel)? Read from the list the dialog loads; refreshed when the dialog closes.
const bellOn = ref(false);
const blindLabels = {
  Never: 'shell.group.blind.Never',
  Optional: 'shell.group.blind.Optional',
  Default: 'shell.group.blind.Default',
} as const;

// The group level of the browse arrows: the neighbours are the groups in the sidebar's order, Up is home.
const siblings = computed(() => {
  const all = groups.value ?? [];
  const at = all.findIndex((g) => g.id === groupId.value);
  const link = (id: string | undefined) => (id ? `/groups/${id}` : null);
  return { previous: at > 0 ? link(all[at - 1]?.id) : null, next: at >= 0 ? link(all[at + 1]?.id) : null };
});
const actions = computed(() =>
  group.value
    ? resolveActions(groupActions, {
      group: group.value,
      infoOpen: infoOpen.value,
      home: () => void router.push('/'),
      newCase: () => void router.push(`/groups/${group.value?.id}/new`),
      toggleInfo: () => { infoOpen.value = !infoOpen.value; },
      openSettings: () => { dialog.value = 'settings'; },
      openMembers: () => { dialog.value = 'members'; },
      canTasks: group.value.access.isModerator || isSystemAdmin(session.me.value),
      openTasks: () => void router.push(`/groups/${group.value?.id}/tasks`),
    })
    : [],
);

function go(move: LevelMove) {
  const target = move === 'up' ? '/' : move === 'previous' ? siblings.value.previous : siblings.value.next;
  if (target) void router.push(target);
}

useLevelKeys({ move: go });

function showNotFound() {
  status.value = 'notFound';
  pageTitle.value = { key: 'common.notFound.title' };
}

async function load() {
  activeGroupId.value = groupId.value;
  notice.value = draftNotice.value?.groupId === groupId.value ? { caseId: draftNotice.value.caseId } : null;
  draftNotice.value = null;
  if (group.value?.id !== groupId.value) {
    status.value = 'loading';
    infoOpen.value = false;
    group.value = null;
  }

  const requested = groupId.value;
  const details = await getGroup(requested);
  if (requested !== groupId.value) return;
  if (!details.ok) {
    const outcome = loadOutcome(details);
    if (outcome.kind === 'signedOut') {
      await session.refresh();
      await router.replace('/login');
    } else if (outcome.kind === 'notFound') {
      showNotFound();
    } else {
      errorKey.value = outcome.messageKey;
      status.value = 'error';
    }
    return;
  }

  const wasLoading = status.value === 'loading';
  group.value = details.data;
  status.value = 'ready';
  if (details.data.access.isMember) void loadBell();
  else bellOn.value = false;
  pageTitle.value = { text: details.data.name };
  if (wasLoading && (document.activeElement === null || document.activeElement === document.body)) {
    block.value?.focusHeading();
  }
}

async function loadBell() {
  const requested = groupId.value;
  const result = await getGroupSubscriptions();
  if (requested !== groupId.value) return;
  bellOn.value = result.ok && anySourceOn(result.data.find((s) => s.groupId === requested)?.sources);
}

function notificationsClosed() {
  dialog.value = null;
  void loadBell();
}

async function confirmMarkRead() {
  dialog.value = null;
  const result = await markGroupRead(groupId.value);
  if (result.ok) {
    await list.value?.reload();
    if (!isStreamOpen()) void refreshCounts();
  }
}

async function settingsSaved(values: GroupSettingsValues) {
  if (!group.value) return;
  Object.assign(group.value, values);
  pageTitle.value = { text: values.name };
  void refreshCounts();
}

async function membersChanged() {
  const result = await getGroup(groupId.value);
  if (result.ok && group.value) group.value.memberCount = result.data.memberCount;
}

watch(groupId, load, { immediate: true });
onBeforeUnmount(() => {
  activeGroupId.value = null;
});
</script>

<template>
  <NotFoundPage v-if="status === 'notFound'" />
  <AppShell v-else>
    <main class="page-wide">
      <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <template v-else-if="status === 'error'">
        <h1 tabindex="-1">{{ t('shell.caseList.pageTitle') }}</h1>
        <div class="note bad" role="alert">{{ t(errorKey) }}</div>
        <button type="button" class="sbtn" @click="load">{{ t('shell.retry') }}</button>
      </template>
      <template v-else-if="group">
        <WindowBlock
          ref="block" :title="group.name" :browse-label="t('shell.browse.groups')" :previous="siblings.previous" up="/" :next="siblings.next"
          :up-hint="t('shell.nav.home')" :hint="t('shell.browse.hint.group')" :actions="actions" data-testid="group-header"
        >
          <dl v-if="infoOpen" class="bmeta" data-testid="group-meta">
            <div><dt>{{ t('shell.group.community') }}</dt><dd>{{ group.communityName }}</dd></div>
            <div v-if="group.moderators.length > 0">
              <dt>{{ t('shell.group.moderators') }}</dt>
              <dd>
                <template v-for="(moderator, index) in group.moderators" :key="moderator.userId">
                  <template v-if="index > 0">, </template><PersonName :person="moderator" />
                </template>
              </dd>
            </div>
            <div><dt>{{ t('shell.group.members') }}</dt><dd data-testid="member-count">{{ group.memberCount }}</dd></div>
            <div><dt>{{ t('shell.group.blindOpinions') }}</dt><dd data-testid="blind-mode">{{ t(blindLabels[group.blindOpinions]) }}</dd></div>
            <div v-if="group.access.canManage">
              <dt>{{ t('shell.group.admin') }}</dt><dd><RouterLink class="link" :to="`/admin/groups/${group.id}`" data-testid="admin-link">{{ t('shell.group.adminPage') }}</RouterLink></dd>
            </div>
            <div v-if="group.description" class="wide"><dd data-testid="group-description">{{ group.description }}</dd></div>
          </dl>
        </WindowBlock>
        <div v-if="notice" class="note ok" role="status" data-testid="draft-notice">
          {{ t('shell.wizard.draftSavedNote') }} ·
          <RouterLink class="link" :to="`/cases/${notice.caseId}/wizard`">{{ t('shell.wizard.continue') }}</RouterLink>
        </div>

        <CaseList ref="list" kind="group" :group-id="group.id" :highlight="highlight" @loaded="(page: CasePage) => (unreadCount = page.unreadCount)" @not-found="showNotFound">
          <template #toolbar>
            <button
              type="button" class="chip" :disabled="unreadCount === 0" :title="t('shell.caseList.markAll')" :aria-label="t('shell.caseList.markAll')"
              data-testid="mark-all" @click="dialog = 'markRead'"
            >
              <Icon name="check" size="18" /> {{ t('shell.caseList.markAll') }}
            </button>
            <button
              v-if="group.access.isMember" type="button" class="chip bell" :class="{ on: bellOn }" :title="bellLabel" :aria-label="bellLabel"
              :data-state="bellOn ? 'on' : 'off'" data-testid="group-notifications" @click="dialog = 'notifications'"
            >
              <Icon name="notifications" size="18" /><span v-if="bellOn" class="dot" aria-hidden="true" />
            </button>
          </template>
        </CaseList>

        <ModalDialog v-if="dialog === 'settings'" :title="t('shell.groupActions.settings')" :subtitle="group.name" @close="dialog = null">
          <GroupSettingsPanel :group="group" sticky @saved="settingsSaved" @cancel="dialog = null" />
        </ModalDialog>
        <ModalDialog v-if="dialog === 'members'" :title="t('shell.groupActions.members')" :subtitle="group.name" wide @close="dialog = null">
          <MembershipGrid view="groupMembers" :owner-id="group.id" :scope-name="group.communityName" testid="group-members" :address="false" @saved="membersChanged" />
        </ModalDialog>
        <SubscriptionDialog v-if="dialog === 'notifications'" :group-id="group.id" :group-name="group.name" @close="notificationsClosed" />
        <ConfirmDialog
          v-if="dialog === 'markRead'" :title="t('shell.caseList.markAll')" :message="t('shell.caseList.markAllConfirm', { n: unreadCount })"
          :confirm-label="t('shell.caseList.markAllButton')" @confirm="confirmMarkRead" @cancel="dialog = null"
        />
      </template>
    </main>
  </AppShell>
</template>

<style scoped>
/* GRPBELL1: icon only (fits the toolbar on a phone). On: the accent fill of an active chip and a dot on the bell, so the two states differ by shape and fill, not by colour alone. */
.bell { position: relative; display: inline-flex; align-items: center; padding: 5px 8px; }
.bell .dot { position: absolute; top: 3px; right: 4px; width: 8px; height: 8px; border-radius: 50%; background: var(--accent); border: 1.5px solid var(--accent-soft); }
</style>
