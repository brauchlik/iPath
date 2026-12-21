<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { downloadUrl, saveSettings, uploadVersion, usages, type QuestionnaireDetail, type QuestionnaireSettings } from '../api/questionnaires';
import { failText } from '../admin/failText';
import { useUnsavedGuard } from '../admin/unsavedChanges';
import LhcForm from '../components/LhcForm.vue';
import StickySaveBar from '../components/StickySaveBar.vue';
import { formatShortDate } from '../i18n/formatDate';
import { isLocale, localeNames, type Locale } from '../i18n/locale';
import BodySiteChips from './BodySiteChips.vue';
import FhirIdDialog from './FhirIdDialog.vue';
import type { FhirQuestionnaire } from './fhir';
import { questionnaireLanguage, primaryLanguage, readableText, templateFor, type TemplateText, type TextMode } from './responseToText';
import { TemplateBlocks } from './TemplateBlocks';
import type { TemplateBlock } from './templateMarkdown';
import TemplateEditor from './TemplateEditor.vue';
import { sendVersion } from './uploadFlow';

// Mockup 16, Settings tab: Identity, Form (upload / download, the live preview), Readable text (mode, templates, Preview text), one
// Save / Cancel. The readable text is plain text and shown as text (white-space: pre-line), never as HTML.
const props = defineProps<{ detail: QuestionnaireDetail; questionnaire: FhirQuestionnaire | null }>();
const emit = defineEmits<{ saved: [settings: QuestionnaireSettings]; uploaded: [] }>();
const { t, locale } = useI18n();

// CTPL1: the one checkbox is the additional usage Annotation; the other additional usages (FollowUp, FinalAssessment) have no control yet and are sent back as they are.
interface Form { name: string; usage: QuestionnaireDetail['usage']; commentTemplate: boolean; bodySites: string[]; sortOrder: number; textMode: TextMode; templates: TemplateText[] }
const fromDetail = (d: QuestionnaireDetail): Form => ({
  name: d.name, usage: d.usage, commentTemplate: (d.alsoUsages ?? []).includes('Annotation'), bodySites: [...d.bodySites], sortOrder: d.sortOrder ?? 0, textMode: d.textMode,
  templates: d.templates.map((x) => ({ ...x })),
});
const alsoUsagesOf = (f: Form): QuestionnaireDetail['alsoUsages'] => [
  ...(props.detail.alsoUsages ?? []).filter((u) => u !== 'Annotation'),
  ...(f.commentTemplate && f.usage !== 'Annotation' ? ['Annotation' as const] : []),
];
const form = ref<Form>(fromDetail(props.detail));
const saved = ref<Form>(fromDetail(props.detail));
const dirty = computed(() => JSON.stringify(form.value) !== JSON.stringify(saved.value));
useUnsavedGuard(computed(() => (dirty.value ? 1 : 0)));
const message = ref('');
const bad = ref(false);
const saving = ref(false);
const lhc = ref<InstanceType<typeof LhcForm> | null>(null);
const generated = ref<{ heading: string; text: string; blocks: TemplateBlock[] | null } | null>(null);
const picker = ref<HTMLInputElement | null>(null);
const pending = ref<File | null>(null);
const mismatch = ref<{ fileId: string; fhirId: string } | null>(null);
const uploading = ref(false);

// A new detail (after a save, the Active switch or an upload) is the new baseline; edits not saved yet stay in the form.
watch(() => props.detail, (d) => {
  const clean = !dirty.value;
  saved.value = fromDetail(d);
  if (clean) form.value = fromDetail(d);
});

const current = computed(() => props.detail.currentVersion);
const usageLabel = (value: string) => ({
  CaseDescription: t('questionnaire.usages.CaseDescription'),
  Annotation: t('questionnaire.usages.Annotation'),
  FollowUp: t('questionnaire.usages.FollowUp'),
  FinalAssessment: t('questionnaire.usages.FinalAssessment'),
}[value] ?? value);
const meta = computed(() => [
  t('questionnaire.form.fhir'),
  t('questionnaire.form.items', { n: current.value.itemCount }),
  t('questionnaire.form.uploaded', { date: formatShortDate(current.value.uploadedOn, locale.value as Locale) }),
  current.value.fileName,
].filter(Boolean).join(' · '));

function previewText() {
  const response = lhc.value?.response() ?? null;
  const language = locale.value as Locale;
  // TPLLANG1: the template follows the form's language; the heading names that language (the reader's when the form has none).
  const formLanguage = questionnaireLanguage(props.questionnaire);
  const templateLanguage = formLanguage ? primaryLanguage(formLanguage) : language;
  const template = templateFor(form.value.templates, language, formLanguage);
  const { mode, text, blocks } = readableText(props.questionnaire, response, form.value.textMode, template, {
    yes: t('questionnaire.text.yes'),
    no: t('questionnaire.text.no'),
    attachment: t('questionnaire.text.attachment'),
  });
  const heading = mode === 'Summary'
    ? t('questionnaire.text.headingSummary')
    : mode === 'Template'
      ? t('questionnaire.text.headingTemplate')
      : form.value.textMode === 'Template'
        ? t('questionnaire.text.headingFallback', { language: isLocale(templateLanguage) ? localeNames[templateLanguage] : templateLanguage })
        : t('questionnaire.text.headingList');
  generated.value = { heading, text: response ? text || t('questionnaire.text.empty') : t('questionnaire.text.noForm'), blocks: response && text ? blocks : null };
}

watch(() => form.value.textMode, () => { generated.value = null; });

async function save() {
  // An emptied number field is "" (v-model.number); the server would keep the old order silently, so it is refused here.
  if (!Number.isInteger(form.value.sortOrder) || form.value.sortOrder < 0 || form.value.sortOrder > 9999) {
    bad.value = true;
    message.value = t('questionnaire.sortOrderInvalid');
    return;
  }

  saving.value = true;
  message.value = '';
  const { name, usage, bodySites, sortOrder, textMode, templates } = form.value;
  const result = await saveSettings(props.detail.id, { revision: props.detail.revision, name, usage, bodySites, sortOrder, textMode, templates, alsoUsages: alsoUsagesOf(form.value) });
  saving.value = false;
  if (!result.ok) {
    bad.value = true;
    message.value = result.code === 'Questionnaire.RevisionConflict' ? t('questionnaire.revisionConflict') : failText(t, result);
    return;
  }

  bad.value = false;
  message.value = t('questionnaire.saved');
  saved.value = { ...form.value };
  emit('saved', result.data);
}

function cancel() {
  form.value = fromDetail(props.detail);
  message.value = '';
}

async function upload(importAnyway: boolean) {
  if (!pending.value) return;
  const file = pending.value;
  uploading.value = true;
  message.value = '';
  const step = await sendVersion((anyway) => uploadVersion(props.detail.id, file, anyway), importAnyway);
  uploading.value = false;
  if (step.kind === 'mismatch') {
    mismatch.value = { fileId: step.fileId, fhirId: step.fhirId };
    return;
  }

  mismatch.value = null;
  pending.value = null;
  if (step.kind === 'failed') {
    bad.value = true;
    message.value = step.result.ok ? '' : failText(t, step.result);
    return;
  }

  bad.value = false;
  message.value = t('questionnaire.form.versionAdded', { n: step.number });
  generated.value = null;
  emit('uploaded');
}

function picked(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0] ?? null;
  (event.target as HTMLInputElement).value = '';
  if (!file) return;
  pending.value = file;
  void upload(false);
}
</script>

<template>
  <div class="tcard" data-testid="questionnaire-settings">
    <div class="tsec">
      <h3>{{ t('questionnaire.identity') }}</h3>
      <div class="trow2">
        <div class="tf">
          <label for="q-fhirid">{{ t('questionnaire.fhirIdLong') }}</label>
          <input id="q-fhirid" :value="detail.fhirId" readonly data-testid="q-fhirid">
          <div class="hint">{{ t('questionnaire.hint.fhirId') }}</div>
        </div>
        <div class="tf">
          <label for="q-name">{{ t('admin.name') }}</label>
          <input id="q-name" v-model="form.name" maxlength="200" data-testid="q-name">
          <div class="hint">{{ t('questionnaire.hint.name') }}</div>
        </div>
      </div>
      <div class="tf">
        <label for="q-usage">{{ t('questionnaire.usage') }}</label>
        <select id="q-usage" v-model="form.usage" data-testid="q-usage">
          <option v-for="u in usages" :key="u" :value="u">{{ usageLabel(u) }}</option>
        </select>
        <div class="hint">{{ t('questionnaire.hint.usage') }}</div>
      </div>
      <div v-if="form.usage !== 'Annotation'" class="tf">
        <label class="check"><input v-model="form.commentTemplate" type="checkbox" data-testid="q-comment-template"> {{ t('questionnaire.commentTemplate.label') }}</label>
        <div class="hint">{{ t('questionnaire.commentTemplate.hint') }}</div>
      </div>
      <div class="tf">
        <label for="q-sites">{{ t('questionnaire.bodySites.label') }}</label>
        <BodySiteChips v-model="form.bodySites" input-id="q-sites" />
        <div class="hint">{{ t('questionnaire.hint.bodySites') }}</div>
      </div>
      <div class="tf">
        <label for="q-order">{{ t('questionnaire.sortOrder') }}</label>
        <input id="q-order" v-model.number="form.sortOrder" type="number" min="0" max="9999" step="1" class="order" data-testid="q-order">
        <div class="hint">{{ t('questionnaire.hint.sortOrder') }}</div>
      </div>
    </div>

    <div class="tsec">
      <h3>{{ t('questionnaire.form.title') }} <span class="grow" /><span class="bd info" data-testid="q-version-badge">{{ t('questionnaire.form.badge', { n: current.number }) }}</span></h3>
      <div class="qbar">
        <button
          type="button" class="abtn adm" :disabled="uploading" :title="t('questionnaire.form.uploadHint', { next: current.number + 1, n: current.number })"
          data-testid="q-upload" @click="picker?.click()"
        >
          {{ t('questionnaire.form.upload') }}
        </button>
        <input ref="picker" type="file" accept=".json,application/json,application/fhir+json" hidden data-testid="q-upload-file" @change="picked">
        <a class="abtn" :href="downloadUrl(detail.id)" download data-testid="q-download">{{ t('questionnaire.form.download') }}</a>
        <span class="meta" data-testid="q-meta">{{ meta }}</span>
      </div>
      <details class="pv" open>
        <summary>{{ t('questionnaire.form.preview') }}</summary>
        <div class="lhcwrap">
          <LhcForm ref="lhc" :questionnaire="questionnaire" testid="q-preview-form" />
        </div>
      </details>
    </div>

    <div class="tsec">
      <h3>{{ t('questionnaire.text.title') }}</h3>
      <div class="tf wide">
        <label for="q-mode">{{ t('questionnaire.text.mode') }}</label>
        <div class="moderow">
          <select id="q-mode" v-model="form.textMode" data-testid="q-mode">
            <option value="Summary">{{ t('questionnaire.text.modeSummary') }}</option>
            <option value="AnswerList">{{ t('questionnaire.text.modeList') }}</option>
            <option value="Template">{{ t('questionnaire.text.modeTemplate') }}</option>
          </select>
          <button type="button" class="abtn primary sm" data-testid="q-preview-text" @click="previewText">{{ t('questionnaire.text.preview') }}</button>
        </div>
        <div class="hint">{{ t('questionnaire.text.modeHint') }}</div>
      </div>
      <TemplateEditor v-if="form.textMode === 'Template'" v-model="form.templates" :questionnaire="questionnaire" :version-number="current.number" />
      <div v-if="generated" class="gentext" data-testid="q-generated">
        <small>{{ generated.heading }}</small>
        <div v-if="generated.blocks" class="txt mdt" data-testid="q-generated-text"><TemplateBlocks :blocks="generated.blocks" /></div>
        <div v-else class="txt" data-testid="q-generated-text">{{ generated.text }}</div>
      </div>
    </div>

    <StickySaveBar
      :dirty="dirty" :saving="saving" :message="message" :failed="bad" save-testid="q-save" cancel-testid="q-cancel" message-testid="q-message"
      @save="save" @cancel="cancel"
    />

    <FhirIdDialog
      v-if="mismatch" :file-id="mismatch.fileId" :fhir-id="mismatch.fhirId" :next-version="current.number + 1" :busy="uploading"
      @cancel="mismatch = null; pending = null" @import-anyway="upload(true)"
    />
  </div>
</template>

<style scoped>
.qbar { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; margin-bottom: 10px; }
.qbar .meta { color: var(--text-3); font-size: 12.5px; }
details.pv { border: 1px solid var(--line); border-radius: var(--radius); margin-top: 12px; }
details.pv summary { padding: 9px 12px; cursor: pointer; font-weight: 600; background: var(--surface-2); border-radius: var(--radius); }
details.pv[open] summary { border-bottom: 1px solid var(--line); border-radius: var(--radius) var(--radius) 0 0; }
.lhcwrap { padding: 8px 12px; max-height: 620px; overflow: auto; }
.tf.wide { max-width: none; }
.moderow { display: flex; gap: 8px; align-items: center; max-width: 620px; }
.moderow select { flex: 1; }
.gentext { margin: 12px 0 0; padding: 12px 14px; border-left: 3px solid var(--accent); background: var(--surface-2); border-radius: 0 6px 6px 0; line-height: 1.6; max-width: 680px; }
.gentext small { display: block; color: var(--text-3); font-size: 11.5px; text-transform: uppercase; letter-spacing: .05em; margin-bottom: 4px; }
.gentext .txt { white-space: pre-line; overflow-wrap: anywhere; }
.tf input.order { max-width: 120px; }
.tf label.check { display: flex; align-items: center; gap: 8px; }
.tf label.check input { width: auto; }
</style>
