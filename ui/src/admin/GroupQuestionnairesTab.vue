<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ApiFailure } from '../api/http';
import { getQuestionnaireLinks, putQuestionnaireLinks, type QuestionnaireLinks } from '../api/questionnaireLinks';
import { errorMessageKey } from '../account/errorMessages';
import { chainPuts, changedUsages, draftOf, inputsOf, type LinkDraft } from '../questionnaires/linkDraft';
import QuestionnaireLinkEditor from '../questionnaires/QuestionnaireLinkEditor.vue';
import StickySaveBar from '../components/StickySaveBar.vue';
import { failText } from './failText';
import { useUnsavedGuard } from './unsavedChanges';

// Group › Questionnaires (QL1): per usage the group inherits the community's list or overrides it with its own. One Save sends one PUT per
// changed usage, each with the settings version the previous answer returned. An empty list goes back to inherited.
const props = defineProps<{ groupId: string }>();
// The group's settings version moved: the settings tab must carry the new one.
const emit = defineEmits<{ saved: [version: number] }>();
const { t } = useI18n();

const links = ref<QuestionnaireLinks | null>(null);
const draft = ref<LinkDraft | null>(null);
const saving = ref(false);
const message = ref('');
const failed = ref(false);
const changes = computed(() => (links.value && draft.value ? changedUsages(draft.value, draftOf(links.value), false) : []));
const pending = computed(() => changes.value.length);
useUnsavedGuard(pending);

const failureText = (failure: ApiFailure) => (failure.code === 'Conflict.Concurrency' ? t('error.Conflict.Concurrency') : t(errorMessageKey(failure)));

async function load() {
  const result = await getQuestionnaireLinks('groups', props.groupId);
  if (!result.ok) {
    failed.value = true;
    message.value = failText(t, result);
    return;
  }

  links.value = result.data;
  draft.value = draftOf(result.data);
}

function cancel() {
  if (links.value) draft.value = draftOf(links.value);
  message.value = '';
}

async function save() {
  if (!links.value || !draft.value) return;
  saving.value = true;
  message.value = '';
  failed.value = false;
  const current = draft.value;
  const outcome = await chainPuts(
    (version, usage, list) => putQuestionnaireLinks('groups', props.groupId, version, usage, list),
    links.value,
    changes.value.map((usage) => ({ usage, links: inputsOf(current[usage], false) })),
  );
  saving.value = false;
  if (!outcome.ok) {
    failed.value = true;
    message.value = failureText(outcome.failure);
    if (outcome.view) {
      links.value = outcome.view;
      message.value = t('questionnaire.links.partial', { message: message.value });
      emit('saved', outcome.view.version);
    }

    return;
  }

  links.value = outcome.view;
  draft.value = draftOf(outcome.view);
  message.value = t('questionnaire.links.saved');
  emit('saved', outcome.view.version);
}

onMounted(load);
</script>

<template>
  <form class="panel" data-testid="group-questionnaires" @submit.prevent>
    <p v-if="!links && !message" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <template v-if="links && draft">
      <p class="hint">{{ t('questionnaire.links.introGroup') }}</p>
      <QuestionnaireLinkEditor v-model:draft="draft" :view="links" owner="group" :disabled="saving" />
    </template>
    <p v-if="message && !links" class="adminmsg" :class="{ bad: failed }" role="status" data-testid="gq-message">{{ message }}</p>
    <StickySaveBar
      v-if="links" :dirty="pending > 0" :saving="saving" :message="message" :failed="failed" save-testid="gq-save" cancel-testid="gq-cancel" message-testid="gq-message"
      @save="save" @cancel="cancel"
    />
  </form>
</template>
