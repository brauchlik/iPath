<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import { getGroup } from '../api/content';
import { getTaskCandidates, startTask } from '../api/tasks';
import type { TaskCandidate, TaskCandidateExclusion, TaskCandidateMatch, TaskStrategy, TaskType } from '../api/types';
import { allowsProposal, typeKeys } from '../content/taskText';
import ModalDialog from './ModalDialog.vue';

// TASK1c/TASK1d: a moderator asks a person to review a case (or, on the case page, asks the owner for the follow-up): propose (the person answers) or assign
// directly. The people come from GET /api/cases/{id}/task-candidates (api-for-ui.md section 7r): the order of the automatic assignment, with the match of
// the person's body-site filter, the workload and, for those the server would not propose, the reason. A follow-up has one candidate, the case's owner, so
// it shows no list. The server still decides eligibility (409 Task.AssigneeNotEligible).
const props = defineProps<{
  caseId: string;
  groupId: string;
  ownerId: string;
  // The task types still free on this case (an open task of a type blocks that type).
  types: TaskType[];
}>();
const emit = defineEmits<{ close: []; done: []; refused: [] }>();
const { t } = useI18n();

const type = ref<TaskType>(props.types[0] ?? 'DiagnosticReview');
const strategy = ref<TaskStrategy | undefined>(undefined);
const people = ref<TaskCandidate[]>([]);
const loadFailed = ref(false);
const loading = ref(true);
const search = ref('');
const showExcluded = ref(false);
const chosen = ref('');
const direct = ref(false);
const deadline = ref('');
const note = ref('');
const sending = ref(false);
const failure = ref('');

const proposalAllowed = computed(() => allowsProposal(strategy.value));
const followUp = computed(() => type.value === 'FollowUp');
// The first date a deadline may take is tomorrow; the server refuses the past and more than a year ahead.
const tomorrow = computed(() => new Date(Date.now() + 86_400_000).toISOString().slice(0, 10));
const lastDay = computed(() => new Date(Date.now() + 364 * 86_400_000).toISOString().slice(0, 10));

const matchKeys: Record<TaskCandidateMatch, string> = {
  specialist: 'shell.tasks.assign.match.specialist',
  generalist: 'shell.tasks.assign.match.generalist',
  other: 'shell.tasks.assign.match.other',
  moderator: 'shell.tasks.assign.match.moderator',
};
const excludedKeys: Record<TaskCandidateExclusion, string> = {
  owner: 'shell.tasks.assign.excluded.owner',
  openTask: 'shell.tasks.assign.excluded.openTask',
  declined: 'shell.tasks.assign.excluded.declined',
};

const hasExcluded = computed(() => people.value.some((person) => person.excluded));
// The owner and the assignee of the open task cannot be chosen; someone who gave the case back can (a moderator may assign them by hand).
const choosable = (person: TaskCandidate) => person.excluded !== 'owner' && person.excluded !== 'openTask';
const shown = computed(() => {
  const needle = search.value.trim().toLowerCase();
  return people.value.filter((person) =>
    (showExcluded.value || !person.excluded)
    && (!needle || person.name.toLowerCase().includes(needle) || (person.organisation ?? '').toLowerCase().includes(needle)));
});
const nameOf = (person: TaskCandidate) => person.name || t('shell.person.ipathUser');
const detailOf = (person: TaskCandidate) =>
  [
    t(matchKeys[person.match]),
    person.organisation,
    person.excluded ? t(excludedKeys[person.excluded]) : null,
  ].filter(Boolean).join(' · ');

async function loadPeople() {
  loading.value = true;
  const result = await getTaskCandidates(props.caseId);
  loading.value = false;
  loadFailed.value = !result.ok;
  people.value = result.ok ? result.data.candidates : [];
}

async function send() {
  failure.value = '';
  const assigneeId = followUp.value ? props.ownerId : chosen.value;
  if (!assigneeId) {
    failure.value = 'shell.tasks.assign.choosePerson';
    return;
  }

  sending.value = true;
  const result = await startTask(props.caseId, {
    type: type.value,
    assigneeId,
    direct: direct.value || !proposalAllowed.value,
    note: note.value.trim() || null,
    deadline: deadline.value ? new Date(`${deadline.value}T23:59:00`).toISOString() : null,
  });
  sending.value = false;
  if (result.ok) {
    emit('done');
    return;
  }

  failure.value = errorMessageKey(result);
  // The case's task state may have moved on (Task.AlreadyOpen, the case is no longer published): the page reads it again.
  emit('refused');
}

onMounted(async () => {
  const [group] = await Promise.all([getGroup(props.groupId), followUp.value ? Promise.resolve() : loadPeople()]);
  if (group.ok) strategy.value = group.data.tasks?.effectiveStrategy;
  // Under a strategy that does not allow proposals, "assign directly" is the only way.
  direct.value = !allowsProposal(strategy.value);
});

// The follow-up kind needs no list; the list is read when the kind changes to a review.
function pick(next: TaskType) {
  type.value = next;
  if (next !== 'FollowUp' && people.value.length === 0 && !loadFailed.value) void loadPeople();
}
</script>

<template>
  <ModalDialog :title="t('shell.tasks.assign.title')" @close="emit('close')">
    <form class="tform" data-testid="task-assign" @submit.prevent="send">
      <div v-if="types.length > 1" class="field" role="group" :aria-label="t('shell.tasks.assign.type')">
        <div class="seg">
          <button v-for="candidate in types" :key="candidate" type="button" :class="{ on: type === candidate }" :aria-pressed="type === candidate" @click="pick(candidate)">
            {{ t(typeKeys[candidate]) }}
          </button>
        </div>
      </div>
      <template v-if="!followUp">
        <div class="field">
          <label class="lbl" for="task-person-search">{{ t('shell.tasks.assign.person') }}</label>
          <input id="task-person-search" v-model="search" class="inp" type="search" :placeholder="t('shell.tasks.assign.search')" maxlength="100" data-testid="task-person-search">
        </div>
        <p v-if="loading" class="hint" aria-busy="true">{{ t('common.loading') }}</p>
        <p v-else-if="loadFailed" class="err" role="alert">{{ t('common.error.generic') }}</p>
        <p v-else-if="shown.length === 0" class="hint" data-testid="task-no-people">{{ t('shell.tasks.assign.nobody') }}</p>
        <ul v-else class="tpeople" data-testid="task-people">
          <li v-for="person in shown" :key="person.userId">
            <label class="tperson" :class="{ off: !choosable(person) }">
              <input v-model="chosen" type="radio" name="task-person" :value="person.userId" :disabled="!choosable(person)">
              <span class="pn">{{ nameOf(person) }}</span>
              <span class="po" :data-match="person.match">{{ detailOf(person) }}</span>
              <span class="pw" data-testid="task-person-load">{{ t('shell.tasks.assign.openTasks', person.openReviewTasks) }}</span>
            </label>
          </li>
        </ul>
        <label v-if="hasExcluded" class="hint tshow">
          <input v-model="showExcluded" type="checkbox" data-testid="task-show-excluded"> {{ t('shell.tasks.assign.showExcluded') }}
        </label>
        <p class="hint">{{ t('shell.tasks.assign.rankHint') }}</p>
      </template>
      <p v-else class="hint" data-testid="task-followup-note">{{ t('shell.tasks.assign.followUpOwner') }}</p>

      <div class="field" role="group" :aria-label="t('shell.tasks.assign.how')">
        <div class="seg">
          <button type="button" :class="{ on: !direct }" :aria-pressed="!direct" :disabled="!proposalAllowed" data-testid="task-propose" @click="direct = false">{{ t('shell.tasks.assign.propose') }}</button>
          <button type="button" :class="{ on: direct }" :aria-pressed="direct" data-testid="task-direct" @click="direct = true">{{ t('shell.tasks.assign.direct') }}</button>
        </div>
        <p class="hint">{{ direct ? t('shell.tasks.assign.directHint') : t('shell.tasks.assign.proposeHint') }}</p>
        <p v-if="!proposalAllowed && strategy" class="hint" data-testid="task-no-proposal">{{ t('shell.tasks.assign.noProposal') }}</p>
      </div>
      <div class="field">
        <label class="lbl" for="task-deadline">{{ t('shell.tasks.assign.deadline') }}</label>
        <input id="task-deadline" v-model="deadline" class="inp narrow" type="date" :min="tomorrow" :max="lastDay" data-testid="task-deadline">
      </div>
      <div class="field">
        <label class="lbl" for="task-note">{{ t('shell.tasks.assign.note') }}</label>
        <textarea id="task-note" v-model="note" class="inp" rows="3" maxlength="500" data-testid="task-note-input" />
      </div>
      <p v-if="failure" class="err" role="alert" data-testid="task-assign-error">{{ t(failure) }}</p>
    </form>
    <template #footer="{ close }">
      <button type="button" class="sbtn" @click="close()">{{ t('common.cancel') }}</button>
      <button type="button" class="sbtn pri" :disabled="sending" data-testid="task-assign-send" @click="send">
        {{ direct || !proposalAllowed ? t('shell.tasks.assign.sendDirect') : t('shell.tasks.assign.sendPropose') }}
      </button>
    </template>
  </ModalDialog>
</template>
