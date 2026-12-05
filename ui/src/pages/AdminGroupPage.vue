<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { getGroup } from '../api/content';
import type { GroupDetails, GroupSettingsValues } from '../api/types';
import { errorMessageKey } from '../account/errorMessages';
import { loadOutcome } from '../content/loadOutcome';
import { pageTitle } from '../session/pageTitle';
import { useSession } from '../session/useSession';
import GroupSettingsPanel from '../components/GroupSettingsPanel.vue';
import MembershipGrid from '../admin/MembershipGrid.vue';
import AdminDetailPage from '../admin/AdminDetailPage.vue';
import AdminDetailTabs from '../admin/AdminDetailTabs.vue';
import GroupQuestionnairesTab from '../admin/GroupQuestionnairesTab.vue';
import { administers } from '../session/adminRoles';

// The admin page of one group, for community admins and the system admin: the same settings and members panels as the
// group page's dialogs, in tabs (principle 9). Anyone else gets the ordinary "page not found".
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const session = useSession();
const status = ref<'loading' | 'ready' | 'notFound' | 'error'>('loading');
const errorKey = ref('');
const group = ref<GroupDetails | null>(null);
const me = session.me;
const tabs = computed(() => [
  { key: 'settings', label: t('shell.groupActions.settings') },
  { key: 'members', label: t('shell.groupActions.members') },
  { key: 'questionnaires', label: t('admin.questionnaires') },
]);
const groupId = computed(() => String(route.params.groupId));

onMounted(async () => {
  const result = await getGroup(groupId.value);
  if (!result.ok) {
    const outcome = loadOutcome(result);
    if (outcome.kind === 'signedOut') {
      await session.refresh();
      await router.replace('/login');
      return;
    }

    status.value = outcome.kind === 'notFound' ? 'notFound' : 'error';
    errorKey.value = errorMessageKey(result);
    return;
  }

  if (!result.data.access.canManage) {
    status.value = 'notFound';
    return;
  }

  group.value = result.data;
  pageTitle.value = { text: result.data.name };
  status.value = 'ready';
});

// The links moved the group's settings version: the settings tab must carry the new one.
function versionMoved(version: number) {
  if (group.value) group.value.version = version;
}

function saved(values: GroupSettingsValues) {
  if (group.value) Object.assign(group.value, values);
}
</script>

<template>
  <AdminDetailPage :status="status" :error="t(errorKey)">
    <template v-if="group">
      <h1 tabindex="-1" data-testid="admin-group-title">{{ group.name }}</h1>
      <p class="sub">{{ group.communityName }} · <RouterLink class="link" to="/admin/groups">{{ t('admin.groups') }}</RouterLink> · <RouterLink class="link" :to="`/groups/${group.id}`">{{ t('shell.group.backToGroup') }}</RouterLink></p>
      <AdminDetailTabs :tabs="tabs" :wide="['settings', 'members', 'questionnaires']" testid="admin-group">
        <template #tab-settings>
          <GroupSettingsPanel :group="group" sticky @saved="saved" />
          <h2>{{ t('admin.communityLabel') }}</h2>
          <p data-testid="group-community">
            <RouterLink v-if="administers(me, group.communityId)" class="link" :to="`/admin/communities/${group.communityId}`">{{ group.communityName }}</RouterLink>
            <template v-else>{{ group.communityName }}</template>
          </p>
        </template>
        <template #tab-members="{ active }">
          <MembershipGrid v-if="active" view="groupMembers" :owner-id="group.id" :scope-name="group.communityName" testid="group-members" />
        </template>
        <template #tab-questionnaires="{ active }"><GroupQuestionnairesTab v-if="active" :group-id="group.id" @saved="versionMoved" /></template>
      </AdminDetailTabs>
    </template>
  </AdminDetailPage>
</template>
