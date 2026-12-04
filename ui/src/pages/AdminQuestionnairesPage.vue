<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import type { GridRequest } from '../api/admin';
import { createQuestionnaire, listQuestionnaires, questionnaireCounts, usages, type QuestionnaireRow, type QuestionnaireUsage } from '../api/questionnaires';
import AdminListPage from '../admin/AdminListPage.vue';
import type { GridHandle } from '../admin/gridHandle';
import { failText } from '../admin/failText';
import { formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { peekQuestionnaire } from '../questionnaires/uploadFlow';
import NewQuestionnaireForm from '../questionnaires/NewQuestionnaireForm.vue';
import { distinctOwners, ownerRoute } from '../questionnaires/usedBy';

// Questionnaires (mockup 15, list page): search, usage filter and "＋ New" in the title row, Active / Inactive / All chips with
// counts, the sortable table; a row opens the detail. New = upload a file: the FHIR id and name come from it and may be edited
// before the first save (the server rewrites the id in the stored JSON).
const { t, locale } = useI18n();
const router = useRouter();
const page = ref<GridHandle | null>(null);
const usage = ref('');
const picker = ref<HTMLInputElement | null>(null);
const file = ref<File | null>(null);
const peeked = ref({ id: '', title: '' });
const message = ref('');
const busy = ref(false);
const chips = computed(() => [
  { key: 'active', label: t('admin.chip.active') },
  { key: 'inactive', label: t('questionnaire.chip.inactive') },
  { key: 'all', label: t('admin.chip.all') },
]);
const columns = computed(() => [
  { key: 'name', label: t('admin.name'), sortable: true },
  { key: 'usage', label: t('questionnaire.usage'), sortable: true, hidePhone: true },
  { key: 'version', label: t('questionnaire.version'), sortable: true, hidePhone: true },
  { key: 'usedBy', label: t('questionnaire.usedBy'), hidePhone: true },
  { key: 'active', label: t('questionnaire.status'), sortable: true, cls: 'phone-chip col-fix' },
  { key: 'updated', label: t('questionnaire.updated'), sortable: true, hidePhone: true, cls: 'col-fix' },
]);
const crumbs = computed(() => [{ label: t('admin.title'), to: '/admin' }, { label: t('admin.questionnaires') }]);
const usageLabel = (value: string) => ({
  CaseDescription: t('questionnaire.usages.CaseDescription'),
  Annotation: t('questionnaire.usages.Annotation'),
  FollowUp: t('questionnaire.usages.FollowUp'),
  FinalAssessment: t('questionnaire.usages.FinalAssessment'),
}[value] ?? value);

async function load(request: GridRequest) {
  const result = await listQuestionnaires(request);
  if (!result.ok) return { ok: false as const };
  return { ok: true as const, items: result.data.items, total: result.data.totalCount };
}

const loadCounts = (request: GridRequest) => questionnaireCounts(request);

async function picked(event: Event) {
  const chosen = (event.target as HTMLInputElement).files?.[0] ?? null;
  (event.target as HTMLInputElement).value = '';
  message.value = '';
  if (!chosen) return;
  const peek = await peekQuestionnaire(chosen);
  if (!peek) {
    message.value = t('questionnaire.new.notAQuestionnaire');
    file.value = null;
    return;
  }

  file.value = chosen;
  peeked.value = peek;
}

async function create(values: { fhirId: string; name: string; usage: QuestionnaireUsage }) {
  if (!file.value) return;
  busy.value = true;
  message.value = '';
  const result = await createQuestionnaire(file.value, values.fhirId, values.name, values.usage);
  busy.value = false;
  if (!result.ok) {
    message.value = result.code === 'Questionnaire.FhirIdTaken' ? t('questionnaire.new.taken') : failText(t, result);
    return;
  }

  await router.push(`/admin/questionnaires/${result.data.id}`);
}

onMounted(() => {
  usage.value = new URLSearchParams(window.location.search).get('x') ?? '';
});
</script>

<template>
  <AdminListPage
    ref="page" :title="t('admin.questionnaires')" :columns="columns" :chips="chips" :load="load" :load-counts="loadCounts"
    :crumbs="crumbs" testid="admin-questionnaires" default-sort="name" :search-placeholder="t('questionnaire.searchHint')"
    :row-link="(q) => `/admin/questionnaires/${q.id}`"
  >
    <template #cell-name="{ row }">{{ row.name }}<small class="qid">{{ row.fhirId }}</small><small class="pline">{{ usageLabel(row.usage) }} · {{ t('questionnaire.version') }} {{ row.versionNumber }}</small></template>
    <template #cell-usage="{ row }">
      {{ usageLabel(row.usage) }}
      <span v-if="(row as QuestionnaireRow).alsoUsages?.includes('Annotation')" class="bd info" data-testid="comment-template-chip">{{ t('questionnaire.commentTemplate.chip') }}</span>
    </template>
    <template #cell-version="{ row }">{{ row.versionNumber }}</template>
    <template #cell-usedBy="{ row }">
      <template v-if="(row as QuestionnaireRow).usedBy.length">
        <template v-for="(owner, i) in distinctOwners((row as QuestionnaireRow).usedBy)" :key="`${owner.kind}${owner.id}`">
          <template v-if="i">, </template><RouterLink class="link" :to="ownerRoute(owner)" data-testid="used-by-link">{{ owner.name }}</RouterLink>
        </template>
      </template>
      <span v-else class="muted" data-testid="used-by-none">{{ t('questionnaire.usedByNone') }}</span>
    </template>
    <template #cell-active="{ row }">
      <span class="bd" :class="row.active ? 'ok' : 'off'">{{ row.active ? t('admin.chip.active') : t('questionnaire.chip.inactive') }}</span>
    </template>
    <template #cell-updated="{ row }">{{ formatShortDate((row as QuestionnaireRow).modifiedOn, locale as Locale) }}</template>
    <template #actions>
      <!-- Mockup 15: search, then the filter, then New (the actions slot comes after the search; the filters slot before it). -->
      <select v-model="usage" :aria-label="t('questionnaire.usage')" data-testid="questionnaires-usage" @change="page?.setExtra(usage)">
        <option value="">{{ t('questionnaire.allUsages') }}</option>
        <option v-for="u in usages" :key="u" :value="u">{{ usageLabel(u) }}</option>
      </select>
      <button type="button" class="abtn adm" data-testid="new-questionnaire" @click="picker?.click()">{{ t('questionnaire.new.button') }}</button>
      <input ref="picker" type="file" accept=".json,application/json,application/fhir+json" hidden data-testid="new-questionnaire-file" @change="picked">
    </template>
    <template #empty>
      <button type="button" class="abtn adm" data-testid="new-questionnaire-empty" @click="picker?.click()">{{ t('questionnaire.new.button') }}</button>
    </template>
    <template #above>
      <NewQuestionnaireForm
        v-if="file" :key="`${file.name}${peeked.id}`" :file-name="file.name" :initial-id="peeked.id" :initial-name="peeked.title" :busy="busy" @create="create" @cancel="file = null"
      />
      <p v-if="message" class="adminmsg bad note" role="alert" data-testid="new-questionnaire-message">{{ message }}</p>
    </template>
  </AdminListPage>
</template>

<style scoped>
.qid { display: block; color: var(--text-3); font-size: 12px; font-weight: 400; }
</style>
