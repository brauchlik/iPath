<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import type { ApiFailure, ApiResult } from '../api/http';
import { acceptTask, cancelTask, completeTask, declineTask, requestFollowUp, returnTask, takeCase } from '../api/tasks';
import type { CaseTask, CaseTasks, Task, TaskAction, TaskType } from '../api/types';
import { actionKeys, staleTaskCodes, stateKeys, typeKeys } from '../content/taskText';
import { formatDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { useNotifications } from '../notifications/useNotifications';
import { hasOwnTask, managesTasks } from '../content/caseTasks';
import ModalDialog from './ModalDialog.vue';
import PersonName from './PersonName.vue';
import TaskAssignDialog from './TaskAssignDialog.vue';
import TaskReasonDialog from './TaskReasonDialog.vue';

// TASK1c, REVIEW2: the task state on the case page (api-for-ui.md section 7r, CaseDetails.tasks). It is no longer a panel in the page:
//  - the assignee's banner (Accept, Decline, Return with a reason, Done) stays on the page as a slim line for the person who has the task, whatever their role;
//  - who has which open task, Cancel and Assign are in a dialog that the toolbar's Tasks button opens, for the people who manage tasks (moderators of the
//    case's group, system admins) only;
//  - "Take this case" (a consultant) and "Ask for a follow-up" (the owner) are hidden for now (the maintainer: moderators only for now): `selfService`.
// A refused action (someone else took the case first, the state moved) shows the message and asks the page to read the case's task state again. No note and
// no reason appear here: those are for the people who work with the task.
const props = defineProps<{ tasks: CaseTasks; caseId: string; groupId: string; ownerId: string; open: boolean }>();
const emit = defineEmits<{ changed: []; 'update:open': [value: boolean] }>();
// REVIEW2: set to true to bring back "Take this case" and "Ask for a follow-up" (in the dialog, which only the people who manage tasks can open).
const selfService = false;
const { t, locale } = useI18n();
const { refreshCount } = useNotifications();

const busy = ref(false);
const failure = ref('');
const dialog = ref<{ kind: 'assign' } | { kind: 'reason'; action: 'Decline' | 'Return' | 'Cancel'; task: CaseTask } | null>(null);
const reasonFailure = ref('');
const date = (iso: string) => formatDate(iso, locale.value as Locale);

const mine = computed(() => props.tasks.open.filter((task) => task.myActions.some((action) => action !== 'Cancel')));
const types = computed<TaskType[]>(() => {
  const open = new Set(props.tasks.open.map((task) => task.type));
  return (['DiagnosticReview', 'FollowUp'] as const).filter((type) => !open.has(type));
});
const manages = computed(() => managesTasks(props.tasks));
const ownTask = computed(() => hasOwnTask(props.tasks));

const bannerKeys: Record<TaskType, Record<'Proposed' | 'Accepted', string>> = {
  DiagnosticReview: { Proposed: 'shell.tasks.banner.review.Proposed', Accepted: 'shell.tasks.banner.review.Accepted' },
  FollowUp: { Proposed: 'shell.tasks.banner.followUp.Proposed', Accepted: 'shell.tasks.banner.followUp.Accepted' },
};
const bannerText = (task: CaseTask) => t(bannerKeys[task.type][task.state === 'Proposed' ? 'Proposed' : 'Accepted']);
// The assignee's buttons in the order of the banner; Cancel is the moderator's and sits on the task line.
const bannerActions = (task: CaseTask): TaskAction[] => (['Accept', 'Decline', 'Return', 'Complete'] as const).filter((action) => task.myActions.includes(action));

// Whatever the answer, the task state is read again and the bell's count follows (the bell's count comes by itself).
function afterwards() {
  emit('changed');
  void refreshCount();
}

// A refusal: the message in our words, and the state of the case read again when it says the state moved on (all the Task.* refusals but the form's own).
function refused(result: ApiFailure): string {
  if ((result.code !== null && staleTaskCodes.has(result.code)) || result.status === 403 || result.status === 404) afterwards();
  return t(errorMessageKey(result));
}

async function run(call: () => Promise<ApiResult<Task>>): Promise<boolean> {
  failure.value = '';
  busy.value = true;
  const result = await call();
  busy.value = false;
  if (result.ok) {
    afterwards();
    return true;
  }

  failure.value = refused(result);
  return false;
}

function act(task: CaseTask, action: TaskAction) {
  if (action === 'Accept') void run(() => acceptTask(task.id));
  else if (action === 'Complete') void run(() => completeTask(task.id));
  else if (action === 'Decline' || action === 'Return' || action === 'Cancel') {
    reasonFailure.value = '';
    dialog.value = { kind: 'reason', action, task };
  }
}

async function confirmReason(reason: string) {
  const current = dialog.value;
  if (current?.kind !== 'reason') return;
  reasonFailure.value = '';
  busy.value = true;
  const call = current.action === 'Return' ? returnTask(current.task.id, reason)
    : current.action === 'Decline' ? declineTask(current.task.id, reason || null) : cancelTask(current.task.id, reason || null);
  const result = await call;
  busy.value = false;
  if (result.ok) {
    dialog.value = null;
    afterwards();
    return;
  }

  const message = refused(result);
  if (result.code !== null && staleTaskCodes.has(result.code)) {
    dialog.value = null;
    failure.value = message;
  } else {
    reasonFailure.value = message;
  }
}

const reasonTitles = { Decline: 'shell.tasks.reason.titleDecline', Return: 'shell.tasks.reason.titleReturn', Cancel: 'shell.tasks.reason.titleCancel' } as const;
</script>

<template>
  <div class="taskbox taskroot" data-testid="case-tasks">
    <div v-if="ownTask" class="tbanners">
      <div v-for="task in mine" :key="task.id" class="tbanner" role="group" :aria-label="t('shell.tasks.bannerLabel')" data-testid="task-banner">
        <p class="tb-text">{{ bannerText(task) }}<template v-if="task.deadline"> {{ t('shell.tasks.due', { date: date(task.deadline) }) }}</template></p>
        <div class="tb-acts">
          <button
            v-for="action in bannerActions(task)" :key="action" type="button" class="sbtn" :class="{ pri: action === 'Accept' || action === 'Complete' }"
            :disabled="busy" :data-testid="`task-${action.toLowerCase()}`" @click="act(task, action)"
          >
            {{ t(actionKeys[action]) }}
          </button>
        </div>
      </div>
      <p v-if="failure && !open" class="err" role="alert" data-testid="task-failure">{{ failure }}</p>
    </div>

    <ModalDialog v-if="open && manages" :title="t('shell.caseActions.tasks')" @close="emit('update:open', false)">
      <div class="taskbox" data-testid="case-tasks-dialog">
        <ul v-if="tasks.open.length > 0" class="topen" data-testid="task-open">
          <li v-for="task in tasks.open" :key="task.id" data-testid="task-open-item">
            <span class="tk-type">{{ t(typeKeys[task.type]) }}</span>
            <span class="tk-state" :class="`ts-${task.state.toLowerCase()}`" data-testid="task-open-state">{{ t(stateKeys[task.state]) }}</span>
            <span class="tk-who"><PersonName :person="task.assignee" /></span>
            <span v-if="task.attempt > 1" class="tk-meta">{{ t('shell.tasks.attempt', { n: task.attempt }) }}</span>
            <span v-if="task.deadline" class="tk-meta">{{ t('shell.tasks.due', { date: date(task.deadline) }) }}</span>
            <button v-if="task.myActions.includes('Cancel')" type="button" class="sbtn dng" :disabled="busy" data-testid="task-cancel" @click="act(task, 'Cancel')">
              {{ t(actionKeys.Cancel) }}
            </button>
          </li>
        </ul>
        <p v-else class="hint" data-testid="task-none">{{ t('shell.tasks.none') }}</p>

        <div v-if="tasks.can.assign || (selfService && (tasks.can.take || tasks.can.requestFollowUp))" class="tb-acts">
          <button v-if="tasks.can.assign" type="button" class="sbtn" :disabled="busy" data-testid="task-assign-open" @click="dialog = { kind: 'assign' }">{{ t('shell.tasks.assign.open') }}</button>
          <button v-if="selfService && tasks.can.take" type="button" class="sbtn pri" :disabled="busy" data-testid="task-take" @click="run(() => takeCase(caseId))">{{ t('shell.tasks.take') }}</button>
          <button v-if="selfService && tasks.can.requestFollowUp" type="button" class="sbtn" :disabled="busy" data-testid="task-follow-up" @click="run(() => requestFollowUp(caseId))">{{ t('shell.tasks.askFollowUp') }}</button>
        </div>
        <p v-if="failure" class="err" role="alert" data-testid="task-failure">{{ failure }}</p>
      </div>
    </ModalDialog>

    <TaskAssignDialog
      v-if="dialog?.kind === 'assign'" :case-id="caseId" :group-id="groupId" :owner-id="ownerId" :types="types"
      @close="dialog = null" @done="dialog = null; afterwards()" @refused="afterwards()"
    />
    <TaskReasonDialog
      v-if="dialog?.kind === 'reason'" :title="t(reasonTitles[dialog.action])" :confirm-label="t(actionKeys[dialog.action])" :required="dialog.action === 'Return'"
      :failure="reasonFailure" :busy="busy" @close="dialog = null" @confirm="confirmReason"
    />
  </div>
</template>
