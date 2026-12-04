<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { usages, type QuestionnaireUsage } from '../api/questionnaires';

// The New questionnaire form (R37): the FHIR id and name come from the file and may be edited before the first save; the usage is
// required and chosen here, because a FHIR file does not state it. Create stays disabled until one is chosen.
const props = defineProps<{ fileName: string; initialId: string; initialName: string; busy?: boolean }>();
const emit = defineEmits<{ create: [values: { fhirId: string; name: string; usage: QuestionnaireUsage }]; cancel: [] }>();
const { t } = useI18n();
const fhirId = ref(props.initialId);
const name = ref(props.initialName);
const usage = ref<QuestionnaireUsage | ''>('');
const usageLabel = (value: QuestionnaireUsage) => ({
  CaseDescription: t('questionnaire.usages.CaseDescription'),
  Annotation: t('questionnaire.usages.Annotation'),
  FollowUp: t('questionnaire.usages.FollowUp'),
  FinalAssessment: t('questionnaire.usages.FinalAssessment'),
}[value]);
const canCreate = computed(() => !props.busy && fhirId.value.trim() !== '' && usage.value !== '');

function submit() {
  if (!canCreate.value || usage.value === '') return;
  emit('create', { fhirId: fhirId.value.trim(), name: name.value.trim(), usage: usage.value });
}
</script>

<template>
  <form class="adminform" data-testid="new-questionnaire-form" @submit.prevent="submit">
    <p class="adminmsg">{{ t('questionnaire.new.fromFile', { file: fileName }) }}</p>
    <div class="fld">
      <label for="nq-id">{{ t('questionnaire.fhirId') }}</label>
      <input id="nq-id" v-model="fhirId" class="inp" required data-testid="new-questionnaire-id">
      <p class="adminmsg">{{ t('questionnaire.new.idHint') }}</p>
    </div>
    <div class="fld">
      <label for="nq-name">{{ t('admin.name') }}</label>
      <input id="nq-name" v-model="name" class="inp" data-testid="new-questionnaire-name">
    </div>
    <div class="fld">
      <label for="nq-usage">{{ t('questionnaire.new.usage') }}</label>
      <select id="nq-usage" v-model="usage" class="inp" required data-testid="new-questionnaire-usage">
        <option value="" disabled>{{ t('questionnaire.new.usageChoose') }}</option>
        <option v-for="u in usages" :key="u" :value="u">{{ usageLabel(u) }}</option>
      </select>
      <p class="adminmsg">{{ t('questionnaire.new.usageHint') }}</p>
    </div>
    <div class="adminactions">
      <button type="submit" class="abtn primary" :disabled="!canCreate" data-testid="new-questionnaire-create">{{ t('admin.create') }}</button>
      <button type="button" class="abtn" @click="emit('cancel')">{{ t('common.cancel') }}</button>
    </div>
  </form>
</template>
