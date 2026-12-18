<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getCommunityGeneralForm, setCommunityGeneralForm, type CommunityGeneralForm } from '../api/admin';
import type { ApiFailure } from '../api/http';
import { getQuestionnaireLinks, putQuestionnaireLinks, type QuestionnaireLinks } from '../api/questionnaireLinks';
import { errorMessageKey } from '../account/errorMessages';
import { chainPuts, changedUsages, draftOf, inputsOf, type LinkDraft } from '../questionnaires/linkDraft';
import QuestionnaireLinkEditor from '../questionnaires/QuestionnaireLinkEditor.vue';
import CommunityFormsList from './CommunityFormsList.vue';
import StickySaveBar from '../components/StickySaveBar.vue';
import { failText } from './failText';
import { useUnsavedGuard } from './unsavedChanges';

// Community › Questionnaires: the General form (W1, the fallback case-description form) and the questionnaire links per usage (QL1).
// One Save, one Cancel. The community's settings version is shared and every write moves it: the link PUTs go one after the other, each
// with the version the previous answer returned, and the General form PUT goes last (it takes no version but bumps it).
const props = defineProps<{ communityId: string }>();
// The community's settings version moved with this save (X12): the settings tab must carry the new one.
const emit = defineEmits<{ saved: [] }>();
const { t } = useI18n();

const state = ref<CommunityGeneralForm | null>(null);
const chosen = ref<string | null>(null);
const links = ref<QuestionnaireLinks | null>(null);
const draft = ref<LinkDraft | null>(null);
const saving = ref(false);
const message = ref('');
const failed = ref(false);
const changes = computed(() => (links.value && draft.value ? changedUsages(draft.value, draftOf(links.value), true) : []));
const generalDirty = computed(() => state.value !== null && chosen.value !== state.value.questionnaireId);
const dirty = computed(() => changes.value.length > 0 || generalDirty.value);
const pending = computed(() => changes.value.length + (generalDirty.value ? 1 : 0));
const ready = computed(() => state.value !== null && links.value !== null && draft.value !== null);
useUnsavedGuard(pending);

// QCOMM1: the list of all questionnaires below shares the community's version: a text saved there moves it for the links editor, and a links
// or General form save here reloads the list (new version, new "linked" state).
const formsKey = ref(0);
function moved() {
  formsKey.value += 1;
  emit('saved');
}

function textSaved(version: number) {
  if (links.value) links.value = { ...links.value, version };
  emit('saved');
}

const failureText = (failure: ApiFailure) => (failure.code === 'Conflict.Concurrency' ? t('error.Conflict.Concurrency') : t(errorMessageKey(failure)));

async function load() {
  const [general, linkResult] = await Promise.all([getCommunityGeneralForm(props.communityId), getQuestionnaireLinks('communities', props.communityId)]);
  if (!general.ok || !linkResult.ok) {
    failed.value = true;
    message.value = failText(t, (general.ok ? linkResult : general) as ApiFailure);
    return;
  }

  state.value = general.data;
  chosen.value = general.data.questionnaireId;
  links.value = linkResult.data;
  draft.value = draftOf(linkResult.data);
}

function cancel() {
  chosen.value = state.value?.questionnaireId ?? null;
  if (links.value) draft.value = draftOf(links.value);
  message.value = '';
}

async function save() {
  if (!links.value || !draft.value) return;
  saving.value = true;
  message.value = '';
  failed.value = false;
  const current = draft.value;
  const saved: string[] = [];
  const outcome = await chainPuts(
    (version, usage, list) => putQuestionnaireLinks('communities', props.communityId, version, usage, list),
    links.value,
    changes.value.map((usage) => ({ usage, links: inputsOf(current[usage], true) })),
  );
  if (!outcome.ok) {
    saving.value = false;
    failed.value = true;
    message.value = failureText(outcome.failure);
    if (outcome.view) {
      links.value = outcome.view;
      message.value = t('questionnaire.links.partial', { message: message.value });
      moved();
    }

    return;
  }

  if (changes.value.length) {
    saved.push(t('questionnaire.links.saved'));
    moved();
  }

  if (generalDirty.value) {
    const result = await setCommunityGeneralForm(props.communityId, chosen.value);
    if (!result.ok) {
      saving.value = false;
      failed.value = true;
      links.value = outcome.view;
      message.value = failureText(result);
      return;
    }

    state.value = result.data;
    chosen.value = result.data.questionnaireId;
    saved.push(t('admin.community.gf.saved'));
    moved();
  }

  const fresh = await getQuestionnaireLinks('communities', props.communityId);
  saving.value = false;
  links.value = fresh.ok ? fresh.data : outcome.view;
  draft.value = draftOf(links.value);
  message.value = saved.join(' ');
}

onMounted(load);
</script>

<template>
  <form class="panel" data-testid="community-questionnaires" @submit.prevent>
    <p v-if="!ready && !message" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <template v-if="state && links && draft">
      <div class="tf">
        <label for="general-form">{{ t('admin.community.gf.generalColumn') }}</label>
        <select id="general-form" v-model="chosen" class="inp" data-testid="gf-select">
          <option :value="null">{{ t('admin.community.gf.none') }}</option>
          <option v-for="choice in state.choices" :key="choice.id" :value="choice.id">{{ choice.name }}</option>
        </select>
      </div>
      <p v-if="state.choices.length === 0" class="sub">{{ t('admin.community.gf.empty') }}</p>
      <p class="hint">{{ t('admin.community.gf.intro') }}</p>

      <h2 class="qlh2">{{ t('questionnaire.links.heading') }}</h2>
      <p class="hint">{{ t('questionnaire.links.introCommunity') }}</p>
      <QuestionnaireLinkEditor v-model:draft="draft" :view="links" owner="community" :disabled="saving" />
    </template>
    <p v-if="message && !ready" class="adminmsg" :class="{ bad: failed }" role="status" data-testid="gf-message">{{ message }}</p>
    <StickySaveBar
      v-if="ready" :dirty="dirty" :saving="saving" :message="message" :failed="failed" save-testid="gf-save" cancel-testid="gf-cancel" message-testid="gf-message"
      @save="save" @cancel="cancel"
    />
  </form>
  <div class="panel"><CommunityFormsList :key="formsKey" :community-id="communityId" @saved="textSaved" /></div>
</template>

<style scoped>
.qlh2 { font-size: 16px; margin: 22px 0 4px; }
.tf .inp { max-width: 420px; }
</style>
