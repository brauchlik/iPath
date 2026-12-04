<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useGroups } from '@ui/content/useGroups';
import { useNotifications } from '@ui/notifications/useNotifications';
import { useSession } from '@ui/session/useSession';
import { data } from '../data';

// "New comments", "New cases", then my groups with their unread numbers. The numbers come from the server (the shared counts logic), and
// the live events refetch them; nothing here adds or subtracts.
const { t } = useI18n();
const session = useSession();
const { groups, counts, byCommunity, failed } = useGroups();
const { unread, refreshCount } = useNotifications();
const loading = ref(true);

async function load() {
  loading.value = true;
  const id = await data.loadMe();
  if (id) await data.loadHome(id);
  loading.value = false;
}

onMounted(() => {
  void load();
  // The bell and the waiting tasks: the live stream keeps them current; this one call covers the time before it is open.
  void refreshCount();
});
</script>

<template>
  <main class="m-page" data-testid="home-screen">
    <h1 class="m-title">{{ session.me.value?.profile.firstName ? t('shell.home.welcome', { firstName: session.me.value.profile.firstName }) : t('mobile.home.title') }}</h1>
    <ul class="m-tiles">
      <li>
        <RouterLink class="m-tile" to="/list/new-comments" data-testid="tile-new-comments">
          <span>{{ t('mobile.home.newComments') }}</span><b class="m-count" :class="{ on: counts.newComments > 0 }" data-testid="count-new-comments">{{ counts.newComments }}</b>
        </RouterLink>
      </li>
      <li>
        <RouterLink class="m-tile" to="/list/new-cases" data-testid="tile-new-cases">
          <span>{{ t('mobile.home.newCases') }}</span><b class="m-count" :class="{ on: counts.newCases > 0 }" data-testid="count-new-cases">{{ counts.newCases }}</b>
        </RouterLink>
      </li>
    </ul>
    <ul class="m-list m-taskrow">
      <li>
        <RouterLink class="m-row" to="/tasks" data-testid="tile-tasks">
          <span>{{ t('shell.tasks.myTasks') }}</span>
          <b v-if="(unread.tasksWaiting ?? 0) > 0" class="m-count on" data-testid="count-tasks-waiting">{{ unread.tasksWaiting }}</b>
        </RouterLink>
      </li>
    </ul>

    <h2 class="m-h2">{{ t('mobile.home.groups') }}</h2>
    <p v-if="loading && !groups" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <div v-else-if="failed" class="note bad" role="alert">
      <span>{{ t('mobile.home.loadFailed') }}</span>
      <button type="button" class="linkbtn" @click="load">{{ t('shell.retry') }}</button>
    </div>
    <p v-else-if="!groups || groups.length === 0" class="sub" data-testid="no-groups">{{ t('mobile.home.noGroups') }}</p>
    <template v-else>
      <section v-for="community in byCommunity" :key="community.communityId" class="m-community">
        <h3 class="m-h3">{{ community.communityName }}</h3>
        <ul class="m-list">
          <li v-for="group in community.groups" :key="group.id">
            <RouterLink class="m-row" :to="`/groups/${group.id}`" :data-group="group.id">
              <span>{{ group.name }}</span>
              <b v-if="group.unreadCount > 0" class="m-count on" data-testid="group-unread">{{ group.unreadCount }}</b>
              <span v-else class="m-total">{{ group.totalCount }}</span>
            </RouterLink>
          </li>
        </ul>
      </section>
    </template>
  </main>
</template>
