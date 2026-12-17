<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import type { FhirQuestionnaire, QuestionnaireResponse } from '../questionnaires/fhir';
import { normalizeCodings } from '../questionnaires/normalizeCodings';
import { guardCodingComparison, guardLFormsData, loadLForms, type LFormsApi } from '../questionnaires/lforms';
import { sanitizeQuestionnaire } from '../questionnaires/sanitizeQuestionnaire';
import { pruneToForm, sanitizeResponse } from '../questionnaires/sanitizeResponse';

// The one LHC-Forms widget (admin preview now, the case wizard later): renders a FHIR R4 Questionnaire, fillable, and returns
// what was entered as a QuestionnaireResponse. Only the sanitised copy ever reaches LHC-Forms (N11). Vue renders nothing inside
// the host element; LHC-Forms owns it.
// answers (W1): a stored QuestionnaireResponse to show filled in; untrusted, so it is cleaned (sanitizeResponse) before LHC-Forms sees it.
const props = defineProps<{ questionnaire: FhirQuestionnaire | null; answers?: QuestionnaireResponse | null; testid?: string }>();
const emit = defineEmits<{ ready: []; failed: [] }>();
const { t } = useI18n();
const host = ref<HTMLElement | null>(null);
const status = ref<'loading' | 'ready' | 'error'>('loading');
const error = ref('');
let api: LFormsApi | null = null;
let generation = 0;

// The cleaned response (QCODE1: its display-only answers turned into the form's coded options) merged into the cleaned form; if LHC-Forms refuses the merge the form shows empty rather than not at all.
function withAnswers(lforms: LFormsApi, cleaned: FhirQuestionnaire, stored: QuestionnaireResponse | null | undefined): unknown {
  if (!stored) return cleaned;
  try {
    const definition = lforms.Util.convertFHIRQuestionnaireToLForms(cleaned, 'R4');
    return lforms.Util.mergeFHIRDataIntoLForms('QuestionnaireResponse', normalizeCodings(cleaned, pruneToForm(cleaned, sanitizeResponse(stored))), definition, 'R4');
  } catch {
    return cleaned;
  }
}

async function render() {
  const run = ++generation;
  if (!host.value || !props.questionnaire) return;
  status.value = 'loading';
  try {
    api = await loadLForms();
    if (run !== generation || !host.value) return;
    const cleaned = sanitizeQuestionnaire(props.questionnaire);
    const form = withAnswers(api, cleaned, props.answers);
    const options = { fhirVersion: 'R4', allowHTML: true };
    const draw = (what: unknown) => {
      host.value?.replaceChildren();
      return api!.Util.addFormToPage(what, host.value!, options);
    };
    try {
      await draw(form);
    } catch (e) {
      // The form would not draw with the stored answers merged in: draw it without them (the caller sees an empty form where answers were stored and
      // keeps them safe, see CaseEditForm); only when the bare form fails too is it an error.
      if (form === cleaned) throw e;
      await draw(cleaned);
    }

    // An LHC-Forms without the class to patch up front: patch the form that is on the page now (covers what is typed later).
    if (!guardLFormsData(api)) await guardCodingComparison(host.value);
    if (run !== generation) return;
    status.value = 'ready';
    emit('ready');
  } catch (e) {
    if (run !== generation) return;
    status.value = 'error';
    error.value = String((e as Error)?.message ?? e);
    emit('failed');
  }
}

// null when nothing can be read (not loaded yet, or LHC-Forms refused).
function response(): QuestionnaireResponse | null {
  if (!api || !host.value || status.value !== 'ready') return null;
  try {
    return api.Util.getFormFHIRData('QuestionnaireResponse', 'R4', host.value);
  } catch {
    return null;
  }
}

defineExpose({ response });
watch(() => props.questionnaire, () => void render());
onMounted(() => void render());
onBeforeUnmount(() => {
  generation++;
  host.value?.replaceChildren();
});
</script>

<template>
  <div class="lhcform" :data-testid="testid ?? 'lhc-form'" :data-status="status">
    <p v-if="status === 'loading'" class="sub lhcmsg">{{ t('questionnaire.form.loading') }}</p>
    <p v-else-if="status === 'error'" class="note bad lhcmsg" role="alert">{{ t('questionnaire.form.failed') }} {{ error }}</p>
    <div ref="host" />
  </div>
</template>
