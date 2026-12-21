<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
  getCommunityQuestionnaire,
  listCommunityQuestionnaires,
  setCommunityQuestionnaireText,
  type CommunityQuestionnaire,
  type CommunityQuestionnaireRow,
  type CommunityQuestionnaires,
} from '../api/communityQuestionnaires';
import type { ApiFailure } from '../api/http';
import LhcForm from '../components/LhcForm.vue';
import type { FhirQuestionnaire } from '../questionnaires/fhir';
import { formText } from '../questionnaires/formText';
import type { TemplateText, TextMode } from '../questionnaires/responseToText';
import TemplateEditor from '../questionnaires/TemplateEditor.vue';
import { TemplateBlocks } from '../questionnaires/TemplateBlocks';
import type { TemplateBlock } from '../questionnaires/templateMarkdown';
import { failText } from './failText';

// QCOMM1: Community › Questionnaires, "All questionnaires": every active questionnaire, read only (no upload, version, switch or global setting),
// a preview with sample answers that shows the text as this community will read it, and the community's own text mode and templates of a
// linked questionnaire (empty: the global setting). Nothing of the preview is stored. Every save moves the community's settings version.
const props = defineProps<{ communityId: string }>();
const emit = defineEmits<{ saved: [version: number] }>();
const { t, locale } = useI18n();

const list = ref<CommunityQuestionnaires | null>(null);
const open = ref<CommunityQuestionnaire | null>(null);
const fhir = ref<FhirQuestionnaire | null>(null);
const lhc = ref<InstanceType<typeof LhcForm> | null>(null);
const mode = ref<TextMode | ''>('');
const ownTemplates = ref(false);
const templates = ref<TemplateText[]>([]);
const generated = ref<{ text: string; blocks: TemplateBlock[] | null } | null>(null);
const message = ref('');
const bad = ref(false);
const busy = ref(false);

const modeLabel = (value: TextMode) => ({
  Summary: t('questionnaire.text.modeSummary'),
  AnswerList: t('questionnaire.text.modeList'),
  Template: t('questionnaire.text.modeTemplate'),
}[value]);
const usageLabel = (value: string) => ({
  CaseDescription: t('questionnaire.usages.CaseDescription'),
  Annotation: t('questionnaire.usages.Annotation'),
  FollowUp: t('questionnaire.usages.FollowUp'),
  FinalAssessment: t('questionnaire.usages.FinalAssessment'),
}[value] ?? value);
const usagesOf = (row: CommunityQuestionnaireRow) => [row.usage, ...row.alsoUsages].map(usageLabel).join(', ');
const textSummary = (row: CommunityQuestionnaireRow) =>
  row.ownTextMode || row.ownTemplates
    ? t('questionnaire.community.textOwn', { mode: modeLabel(row.effectiveTextMode) })
    : t('questionnaire.community.textGlobal', { mode: modeLabel(row.textMode) });

const row = computed(() => open.value?.questionnaire ?? null);
const linked = computed(() => (row.value?.linkedFor.length ?? 0) > 0);
const draftMode = computed<TextMode>(() => (mode.value || row.value?.textMode) ?? 'Summary');
const draftTemplates = computed(() => (ownTemplates.value ? templates.value : row.value?.templates ?? []));
const savedMode = computed(() => row.value?.ownTextMode ?? '');
const savedTemplates = computed(() => JSON.stringify(row.value?.ownTemplates ?? []));
const dirty = computed(() => mode.value !== savedMode.value || JSON.stringify(ownTemplates.value ? templates.value.filter((x) => x.text.trim()) : []) !== savedTemplates.value);

const failure = (result: ApiFailure) => (result.code === 'Conflict.Concurrency' ? t('error.Conflict.Concurrency') : failText(t, result));

async function load() {
  const result = await listCommunityQuestionnaires(props.communityId);
  if (!result.ok) {
    bad.value = true;
    message.value = failText(t, result);
    return;
  }

  list.value = result.data;
}

function parse(json: string): FhirQuestionnaire | null {
  try {
    return JSON.parse(json) as FhirQuestionnaire;
  } catch {
    return null;
  }
}

function show(detail: CommunityQuestionnaire) {
  open.value = detail;
  fhir.value = parse(detail.fhir);
  mode.value = detail.questionnaire.ownTextMode ?? '';
  ownTemplates.value = detail.questionnaire.ownTemplates !== null;
  templates.value = (detail.questionnaire.ownTemplates ?? []).map((x) => ({ ...x }));
  generated.value = null;
}

async function openRow(id: string) {
  message.value = '';
  const result = await getCommunityQuestionnaire(props.communityId, id);
  if (!result.ok) {
    bad.value = true;
    message.value = failText(t, result);
    return;
  }

  show(result.data);
}

function close() {
  open.value = null;
  fhir.value = null;
  message.value = '';
}

// Starting own templates from the global ones gives the admin something to edit.
watch(ownTemplates, (on) => {
  if (on && templates.value.length === 0) templates.value = (row.value?.templates ?? []).map((x) => ({ ...x }));
});

watch([draftMode, draftTemplates], () => { generated.value = null; });

function previewText() {
  if (!open.value) return;
  const response = lhc.value?.response() ?? null;
  if (!response) {
    generated.value = { text: t('questionnaire.text.noForm'), blocks: null };
    return;
  }

  const words = { yes: t('questionnaire.text.yes'), no: t('questionnaire.text.no'), attachment: t('questionnaire.text.attachment') };
  const result = formText({ questionnaire: open.value.fhir, response, textMode: draftMode.value, templates: draftTemplates.value }, locale.value, words);
  generated.value = { text: result.text || t('questionnaire.text.empty'), blocks: result.text ? result.blocks : null };
}

async function save() {
  if (!open.value || !list.value) return;
  busy.value = true;
  message.value = '';
  const result = await setCommunityQuestionnaireText(
    props.communityId,
    open.value.questionnaire.id,
    list.value.version,
    mode.value || null,
    ownTemplates.value ? templates.value.filter((x) => x.text.trim()) : [],
  );
  busy.value = false;
  if (!result.ok) {
    bad.value = true;
    message.value = failure(result);
    return;
  }

  bad.value = false;
  message.value = t('questionnaire.community.saved');
  list.value = {
    version: result.data.version,
    items: list.value.items.map((x) => (x.id === result.data.questionnaire.id ? result.data.questionnaire : x)),
  };
  show(result.data);
  emit('saved', result.data.version);
}

onMounted(load);
</script>

<template>
  <section class="cforms" data-testid="community-forms">
    <h2 class="qlh2">{{ t('questionnaire.community.heading') }}</h2>
    <p class="hint">{{ t('questionnaire.community.intro') }}</p>
    <p v-if="!list && !message" class="sub" aria-busy="true">{{ t('common.loading') }}</p>

    <ul v-if="list && !open" class="rows" data-testid="community-forms-list">
      <li v-for="item in list.items" :key="item.id" class="row">
        <button type="button" class="name" data-testid="community-form-open" @click="openRow(item.id)">{{ item.name }}</button>
        <span class="facts">
          {{ t('questionnaire.form.badge', { n: item.currentVersion }) }}
          <template v-if="item.language"> · {{ item.language }}</template>
          · {{ usagesOf(item) }}
          <template v-if="item.bodySites.length"> · {{ item.bodySites.join(', ') }}</template>
        </span>
        <span class="facts" data-testid="community-form-text">{{ textSummary(item) }}<template v-if="item.linkedFor.length === 0"> · {{ t('questionnaire.community.notLinked') }}</template></span>
      </li>
      <li v-if="list.items.length === 0" class="sub">{{ t('questionnaire.community.empty') }}</li>
    </ul>

    <div v-if="open && row" class="detail" data-testid="community-form-detail">
      <button type="button" class="abtn sm" data-testid="community-form-back" @click="close">{{ t('questionnaire.community.back') }}</button>
      <h3>{{ row.name }}</h3>
      <p class="facts">{{ t('questionnaire.form.badge', { n: row.currentVersion }) }}<template v-if="row.language"> · {{ row.language }}</template> · {{ usagesOf(row) }}</p>

      <details class="pv" open>
        <summary>{{ t('questionnaire.form.preview') }}</summary>
        <div class="lhcwrap">
          <LhcForm ref="lhc" :questionnaire="fhir" testid="community-form-preview" />
        </div>
      </details>

      <div class="tf">
        <label for="cq-mode">{{ t('questionnaire.text.mode') }}</label>
        <select id="cq-mode" v-model="mode" :disabled="!linked || busy" data-testid="community-form-mode">
          <option value="">{{ t('questionnaire.community.modeGlobal', { mode: modeLabel(row.textMode) }) }}</option>
          <option value="Summary">{{ modeLabel('Summary') }}</option>
          <option value="AnswerList">{{ modeLabel('AnswerList') }}</option>
          <option value="Template">{{ modeLabel('Template') }}</option>
        </select>
      </div>
      <div class="tf">
        <label class="check"><input v-model="ownTemplates" type="checkbox" :disabled="!linked || busy" data-testid="community-form-own-templates"> {{ t('questionnaire.community.ownTemplates') }}</label>
      </div>
      <TemplateEditor v-if="ownTemplates" v-model="templates" :questionnaire="fhir" :version-number="row.currentVersion" />
      <p v-if="!linked" class="hint" data-testid="community-form-not-linked">{{ t('questionnaire.community.linkFirst') }}</p>

      <div class="acts">
        <button type="button" class="abtn sm" data-testid="community-form-preview-text" @click="previewText">{{ t('questionnaire.text.preview') }}</button>
        <button v-if="linked" type="button" class="abtn primary sm" :disabled="!dirty || busy" data-testid="community-form-save" @click="save">{{ t('common.save') }}</button>
      </div>
      <div v-if="generated !== null" class="gentext" data-testid="community-form-generated">
        <small>{{ t('questionnaire.community.previewHeading', { mode: modeLabel(draftMode) }) }}</small>
        <div v-if="generated.blocks" class="txt mdt"><TemplateBlocks :blocks="generated.blocks" /></div>
        <div v-else class="txt">{{ generated.text }}</div>
      </div>
    </div>
    <p v-if="message" class="adminmsg" :class="{ bad }" role="status" data-testid="community-forms-message">{{ message }}</p>
  </section>
</template>

<style scoped>
.qlh2 { font-size: 16px; margin: 22px 0 4px; }
.rows { list-style: none; padding: 0; margin: 8px 0; }
.row { display: flex; flex-wrap: wrap; gap: 2px 10px; padding: 8px 0; border-bottom: 1px solid var(--line); }
.row .name { font: inherit; font-weight: 600; color: var(--accent); background: none; border: 0; padding: 0; cursor: pointer; text-align: left; overflow-wrap: anywhere; }
.facts { color: var(--text-3); font-size: 12.5px; overflow-wrap: anywhere; }
.row .facts { flex-basis: 100%; }
.detail h3 { margin: 10px 0 2px; overflow-wrap: anywhere; }
details.pv { border: 1px solid var(--line); border-radius: var(--radius); margin: 12px 0; }
details.pv summary { padding: 9px 12px; cursor: pointer; font-weight: 600; background: var(--surface-2); border-radius: var(--radius); }
.lhcwrap { padding: 8px 12px; max-height: 620px; overflow: auto; }
.tf select { max-width: 100%; }
.tf label.check { display: flex; align-items: center; gap: 8px; }
.tf label.check input { width: auto; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; margin: 10px 0; }
.gentext { margin: 12px 0 0; padding: 12px 14px; border-left: 3px solid var(--accent); background: var(--surface-2); border-radius: 0 6px 6px 0; line-height: 1.6; }
.gentext small { display: block; color: var(--text-3); font-size: 11.5px; text-transform: uppercase; letter-spacing: .05em; margin-bottom: 4px; }
.gentext .txt { white-space: pre-line; overflow-wrap: anywhere; }
</style>
