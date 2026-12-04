<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { errorMessageKey } from '@ui/account/errorMessages';
import type { ApiFailure, ApiResult } from '@ui/api/http';
import { acceptTask, declineTask, getMyTasks, returnTask } from '@ui/api/tasks';
import type { MyTaskTab, Task, TaskAction, TaskCounts, TaskPage } from '@ui/api/types';
import TaskList from '@ui/components/TaskList.vue';
import TaskReasonDialog from '@ui/components/TaskReasonDialog.vue';
import { useNotifications } from '@ui/notifications/useNotifications';
import { manager } from '../services';

// MOB8: My tasks on the phone, online only. The web page's tabs and list (the shared TaskList: case as the person may see it, deadline, state), and the three answers a
// person gives to a task proposed to them or accepted by them: Accept, Decline, Return. Completing, cancelling and assigning stay on the web (a device may not call them).
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const notes = useNotifications();
const tabs: readonly MyTaskTab[] = ['waiting', 'inProgress', 'done'];
const tabKeys: Record<MyTaskTab, string> = { waiting: 'shell.tasks.tab.waiting', inProgress: 'shell.tasks.tab.inProgress', done: 'shell.tasks.tab.done' };
const emptyKeys: Record<MyTaskTab, string> = { waiting: 'shell.tasks.empty.waiting', inProgress: 'shell.tasks.empty.inProgress', done: 'shell.tasks.empty.done' };
const tab = computed<MyTaskTab>(() => tabs.find((candidate) => candidate === route.query.tab) ?? 'waiting');
const counts = ref<TaskCounts>({ waiting: 0, inProgress: 0, done: 0 });
const list = ref<InstanceType<typeof TaskList> | null>(null);
const failure = ref('');
const busy = ref(false);
const reasonFor = ref<{ action: 'Decline' | 'Return'; task: Task } | null>(null);
const reasonFailure = ref('');

async function load(page: number, pageSize: number): Promise<ApiResult<TaskPage>> {
  const result = await getMyTasks(tab.value, page, pageSize);
  if (!result.ok) return result;
  counts.value = result.data.counts;
  return { ok: true, status: result.status, data: result.data.page };
}

function choose(next: MyTaskTab) {
  failure.value = '';
  void router.replace({ path: route.path, query: next === 'waiting' ? {} : { tab: next } });
}

// The task moved on (another answer came first, the case is gone) or the call failed: the message in our words, the list and the numbers read again.
async function refreshed() {
  await list.value?.reload();
  void notes.refreshCount();
}

async function run(call: () => Promise<ApiResult<Task>>): Promise<string> {
  busy.value = true;
  const result = await call();
  busy.value = false;
  if (result.ok) {
    await refreshed();
    return '';
  }

  const message = t(errorMessageKey(result as ApiFailure));
  if (result.status === 403 || result.status === 404 || result.status === 409) await refreshed();
  return message;
}

async function act(task: Task, action: TaskAction) {
  failure.value = '';
  if (action === 'Accept') failure.value = await run(() => acceptTask(task.id));
  else if (action === 'Decline' || action === 'Return') {
    reasonFailure.value = '';
    reasonFor.value = { action, task };
  }
}

async function confirmReason(reason: string) {
  const current = reasonFor.value;
  if (!current) return;
  reasonFailure.value = '';
  const message = await run(() => (current.action === 'Return' ? returnTask(current.task.id, reason) : declineTask(current.task.id, reason || null)));
  if (message) reasonFailure.value = message;
  else reasonFor.value = null;
}

// The three answers a phone may give, each only when the server offers it for this task.
const answers: readonly ('Accept' | 'Decline' | 'Return')[] = ['Accept', 'Decline', 'Return'];
const offered = (task: Task | null) => (task ? answers.filter((action) => task.actions.includes(action)) : []);
const actionKey = (action: 'Accept' | 'Decline' | 'Return') => `shell.tasks.action.${action}`;
</script>

<template>
  <main class="m-page" data-testid="tasks-screen">
    <h1 class="m-title">{{ t('shell.tasks.myTasks') }}</h1>
    <p v-if="!manager.online.value" class="note warn" role="status" data-testid="tasks-offline">{{ t('mobile.offline.listNeedsConnection') }}</p>
    <template v-else>
      <div class="filters" role="group" :aria-label="t('shell.tasks.tabs')">
        <button
          v-for="candidate in tabs" :key="candidate" type="button" class="chip" :class="{ on: tab === candidate }" :aria-pressed="tab === candidate"
          :data-testid="`tasks-tab-${candidate}`" @click="choose(candidate)"
        >
          {{ t(tabKeys[candidate]) }} <span class="cnum">{{ counts[candidate] }}</span>
        </button>
      </div>
      <p v-if="failure" class="note bad" role="alert" data-testid="tasks-failure">{{ failure }}</p>
      <TaskList ref="list" :load="load" :reload-key="tab" :empty-text="t(emptyKeys[tab])">
        <template #actions="{ row }">
          <button
            v-for="action in offered(row.task)" :key="action" type="button" class="sbtn" :class="{ pri: action === 'Accept' }" :disabled="busy"
            :data-testid="`task-${action.toLowerCase()}`" @click="act(row.task!, action)"
          >
            {{ t(actionKey(action)) }}
          </button>
        </template>
      </TaskList>
    </template>
    <TaskReasonDialog
      v-if="reasonFor" :title="t(reasonFor.action === 'Return' ? 'shell.tasks.reason.titleReturn' : 'shell.tasks.reason.titleDecline')"
      :confirm-label="t(actionKey(reasonFor.action))" :required="reasonFor.action === 'Return'" :failure="reasonFailure" :busy="busy"
      @close="reasonFor = null" @confirm="confirmReason"
    />
  </main>
</template>
