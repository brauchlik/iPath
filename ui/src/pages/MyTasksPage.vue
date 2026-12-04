<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import type { ApiResult } from '../api/http';
import { getMyTasks } from '../api/tasks';
import type { MyTaskTab, TaskCounts, TaskPage } from '../api/types';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';
import TaskList from '../components/TaskList.vue';

// TASK1c: My tasks (api-for-ui.md section 7r): waiting (proposed to me), in progress (accepted), done (every closed task of mine). A row opens the case,
// where the task's actions are. The tab is the address (?tab=), so a link from the bell's badge or Back lands where it was.
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const session = useSession();
const tabs: readonly MyTaskTab[] = ['waiting', 'inProgress', 'done'];
const tabKeys: Record<MyTaskTab, string> = { waiting: 'shell.tasks.tab.waiting', inProgress: 'shell.tasks.tab.inProgress', done: 'shell.tasks.tab.done' };
const emptyKeys: Record<MyTaskTab, string> = { waiting: 'shell.tasks.empty.waiting', inProgress: 'shell.tasks.empty.inProgress', done: 'shell.tasks.empty.done' };
const tab = computed<MyTaskTab>(() => (tabs.find((candidate) => candidate === route.query.tab) ?? 'waiting'));
const counts = ref<TaskCounts>({ waiting: 0, inProgress: 0, done: 0 });

// The page's call also keeps the tab counts: they come with every page.
async function load(page: number, pageSize: number): Promise<ApiResult<TaskPage>> {
  const result = await getMyTasks(tab.value, page, pageSize);
  if (!result.ok) return result;
  counts.value = result.data.counts;
  return { ok: true, status: result.status, data: result.data.page };
}

function choose(next: MyTaskTab) {
  void router.replace({ path: route.path, query: next === 'waiting' ? {} : { tab: next } });
}

async function signedOut() {
  await session.refresh();
  await router.replace('/login');
}
</script>

<template>
  <AppShell>
    <main class="page-wide">
      <h1 tabindex="-1">{{ t('shell.tasks.myTasks') }}</h1>
      <div class="filters" role="group" :aria-label="t('shell.tasks.tabs')">
        <button
          v-for="candidate in tabs" :key="candidate" type="button" class="chip" :class="{ on: tab === candidate }" :aria-pressed="tab === candidate"
          :data-testid="`tasks-tab-${candidate}`" @click="choose(candidate)"
        >
          {{ t(tabKeys[candidate]) }} <span class="cnum">{{ counts[candidate] }}</span>
        </button>
      </div>
      <TaskList :load="load" :reload-key="tab" :empty-text="t(emptyKeys[tab])" @unauthorized="signedOut" />
    </main>
  </AppShell>
</template>
