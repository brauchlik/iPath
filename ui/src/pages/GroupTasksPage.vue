<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { getGroup } from '../api/content';
import { getGroupTasks } from '../api/tasks';
import type { GroupDetails, GroupTaskView, TaskRow } from '../api/types';
import { useSession } from '../session/useSession';
import { pageTitle } from '../session/pageTitle';
import AppShell from '../components/AppShell.vue';
import TaskAssignDialog from '../components/TaskAssignDialog.vue';
import TaskList from '../components/TaskList.vue';

// TASK1c: the group's task desk for its moderators (api-for-ui.md section 7r): open (proposed or accepted), unassigned (published cases without a review),
// history (closed). A row opens the case; a row of the unassigned view has Assign. Each row says what the automatic assignment did (autoStatus).
// The server answers 403 to anyone who is no moderator of the group and no system admin; the list then says so.
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const session = useSession();
const groupId = computed(() => String(route.params.groupId));
const views: readonly GroupTaskView[] = ['open', 'unassigned', 'history'];
const viewKeys: Record<GroupTaskView, string> = { open: 'shell.tasks.view.open', unassigned: 'shell.tasks.view.unassigned', history: 'shell.tasks.view.history' };
const emptyKeys: Record<GroupTaskView, string> = { open: 'shell.tasks.deskEmpty.open', unassigned: 'shell.tasks.deskEmpty.unassigned', history: 'shell.tasks.deskEmpty.history' };
const view = computed<GroupTaskView>(() => views.find((candidate) => candidate === route.query.view) ?? 'open');
const group = ref<GroupDetails | null>(null);
const list = ref<InstanceType<typeof TaskList> | null>(null);
const assigning = ref<TaskRow | null>(null);

const load = (page: number, pageSize: number) => getGroupTasks(groupId.value, view.value, page, pageSize);

function choose(next: GroupTaskView) {
  void router.replace({ path: route.path, query: next === 'open' ? {} : { view: next } });
}

async function signedOut() {
  await session.refresh();
  await router.replace('/login');
}

async function assigned() {
  assigning.value = null;
  await list.value?.reload();
}

onMounted(async () => {
  const result = await getGroup(groupId.value);
  if (result.ok) {
    group.value = result.data;
    pageTitle.value = { text: `${t('shell.tasks.groupTitle')} · ${result.data.name}` };
  }
});
</script>

<template>
  <AppShell>
    <main class="page-wide">
      <h1 tabindex="-1">{{ t('shell.tasks.groupTitle') }}<template v-if="group"> · {{ group.name }}</template></h1>
      <p class="sub"><RouterLink class="link" :to="`/groups/${groupId}`" data-testid="tasks-back">{{ t('shell.tasks.backToGroup') }}</RouterLink></p>
      <div class="filters" role="group" :aria-label="t('shell.tasks.views')">
        <button
          v-for="candidate in views" :key="candidate" type="button" class="chip" :class="{ on: view === candidate }" :aria-pressed="view === candidate"
          :data-testid="`tasks-view-${candidate}`" @click="choose(candidate)"
        >
          {{ t(viewKeys[candidate]) }}
        </button>
      </div>
      <TaskList ref="list" desk :load="load" :reload-key="`${groupId}/${view}`" :empty-text="t(emptyKeys[view])" @unauthorized="signedOut">
        <template #actions="{ row }">
          <button v-if="view === 'unassigned'" type="button" class="sbtn sm" data-testid="task-row-assign" @click="assigning = row">
            {{ t('shell.tasks.assign.open') }}
          </button>
        </template>
      </TaskList>
      <TaskAssignDialog
        v-if="assigning" :case-id="assigning.case.caseId" :group-id="groupId" :owner-id="assigning.case.owner?.userId ?? ''" :types="['DiagnosticReview']"
        @close="assigning = null" @done="assigned" @refused="list?.reload()"
      />
    </main>
  </AppShell>
</template>
