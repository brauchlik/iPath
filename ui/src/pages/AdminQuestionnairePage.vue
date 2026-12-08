<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { downloadUrl, getQuestionnaire, getQuestionnaireJson, listVersions, setActive, type QuestionnaireDetail, type QuestionnaireVersion } from '../api/questionnaires';
import ActiveSwitch from '../admin/ActiveSwitch.vue';
import AdminCrumb from '../admin/AdminCrumb.vue';
import AdminDetailHeader from '../admin/AdminDetailHeader.vue';
import AdminDetailPage from '../admin/AdminDetailPage.vue';
import AdminDetailTabs from '../admin/AdminDetailTabs.vue';
import PreviewFrame from '../admin/PreviewFrame.vue';
import { failText } from '../admin/failText';
import { formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import type { FhirQuestionnaire } from '../questionnaires/fhir';
import QuestionnaireSettingsTab from '../questionnaires/QuestionnaireSettingsTab.vue';
import { ownerRoute } from '../questionnaires/usedBy';
import { useRowLink } from '../content/useRowLink';
import { pageTitle } from '../session/pageTitle';
import Icon from '../components/Icon.vue';

// One questionnaire (mockup 16 on the anatomy of mockup 15): the header card with the Active switch and the planned Delete, the tabs
// Settings · Usage · Concepts. Usage shows the real link counts per usage, the communities and groups behind them (QL1) and the
// version list; Concepts is a preview.
const { t, locale } = useI18n();
const route = useRoute();
const router = useRouter();
const rowLink = useRowLink();
const status = ref<'loading' | 'ready' | 'notFound' | 'error'>('loading');
const detail = ref<QuestionnaireDetail | null>(null);
const json = ref<FhirQuestionnaire | null>(null);
const versions = ref<QuestionnaireVersion[]>([]);
const switching = ref(false);
const message = ref('');
const questionnaireId = computed(() => String(route.params.id));
const tab = computed(() => (typeof route.params.tab === 'string' && route.params.tab) || 'settings');
const tabs = computed(() => [
  { key: 'settings', label: t('questionnaire.tab.settings') },
  { key: 'usage', label: t('questionnaire.tab.usage') },
  { key: 'concepts', label: t('questionnaire.tab.concepts'), preview: true },
]);
const crumbs = computed(() => [
  { label: t('admin.title'), to: '/admin' },
  { label: t('admin.questionnaires'), to: '/admin/questionnaires' },
  { label: detail.value?.name ?? '' },
]);
const usageLabel = (value: string) => ({
  CaseDescription: t('questionnaire.usages.CaseDescription'),
  Annotation: t('questionnaire.usages.Annotation'),
  FollowUp: t('questionnaire.usages.FollowUp'),
  FinalAssessment: t('questionnaire.usages.FinalAssessment'),
}[value] ?? value);
const date = (iso: string) => formatShortDate(iso, locale.value as Locale);

async function loadDetail() {
  const result = await getQuestionnaire(questionnaireId.value);
  if (!result.ok) {
    status.value = result.status === 404 || result.status === 400 ? 'notFound' : 'error';
    return false;
  }

  detail.value = result.data;
  pageTitle.value = { text: result.data.name };
  return true;
}

async function loadForm() {
  const [form, list] = await Promise.all([getQuestionnaireJson(questionnaireId.value), listVersions(questionnaireId.value)]);
  json.value = form.ok ? form.data : null;
  versions.value = list.ok ? list.data : [];
}

async function toggle(active: boolean) {
  if (!detail.value) return;
  switching.value = true;
  const result = await setActive(detail.value.id, active);
  switching.value = false;
  if (!result.ok) {
    message.value = failText(t, result);
    return;
  }

  message.value = '';
  await loadDetail();
}

async function uploaded() {
  await loadDetail();
  await loadForm();
}

function openTab(key: string) {
  void router.push(`/admin/questionnaires/${questionnaireId.value}${key === 'settings' ? '' : `/${key}`}`);
}

onMounted(async () => {
  if (await loadDetail()) {
    status.value = 'ready';
    await loadForm();
  }
});
</script>

<template>
  <AdminDetailPage :status="status" :error="t('common.error.generic')" desktop-only testid="admin-questionnaire">
    <template v-if="detail">
      <AdminCrumb :items="crumbs" />
      <AdminDetailTabs :tabs="tabs" :active="tab" testid="admin-questionnaire" :wide="['settings', 'usage', 'concepts']" @change="openTab">
        <template #head>
          <AdminDetailHeader :title="detail.name" testid="admin-questionnaire">
            <template #sub>
              <code>{{ detail.fhirId }}</code> · {{ t('questionnaire.headerLine', { n: detail.currentVersion.number, date: date(detail.modifiedOn), by: detail.modifiedByName ?? '—' }) }}
            </template>
            <template #actions>
              <button type="button" class="abtn adm planned" disabled :title="t('questionnaire.deleteTitle')" data-testid="q-delete">{{ t('questionnaire.delete') }}</button>
              <ActiveSwitch
                :model-value="detail.active" :on-label="t('admin.chip.active')" :off-label="t('questionnaire.chip.inactive')"
                :title="t('questionnaire.activeTitle')" :disabled="switching" testid="q-active" @update:model-value="toggle"
              />
            </template>
          </AdminDetailHeader>
        </template>
        <template #tab-settings>
          <p v-if="message" class="note bad" role="alert">{{ message }}</p>
          <QuestionnaireSettingsTab :detail="detail" :questionnaire="json" @saved="loadDetail" @uploaded="uploaded" />
        </template>
        <template #tab-usage>
          <div class="tcard" data-testid="q-usage">
            <div class="tsec"><h3>{{ t('questionnaire.usageTab.byUsage') }}</h3></div>
            <div class="tscroll">
              <table class="mt">
                <thead><tr><th>{{ t('questionnaire.usage') }}</th><th>{{ t('questionnaire.usageTab.communities') }}</th><th>{{ t('questionnaire.usageTab.groups') }}</th></tr></thead>
                <tbody>
                  <tr v-for="count in detail.usageCounts" :key="count.usage" data-testid="q-usage-count">
                    <td>{{ usageLabel(count.usage) }}</td><td data-testid="q-usage-communities">{{ count.communities }}</td><td data-testid="q-usage-groups">{{ count.groups }}</td>
                  </tr>
                </tbody>
              </table>
            </div>
            <div class="tsec"><h3>{{ t('questionnaire.usageTab.usedBy') }}</h3></div>
            <p v-if="detail.usedBy.length === 0" class="ro" data-testid="q-used-by-none">{{ t('questionnaire.usageTab.none') }}</p>
            <div v-else class="tscroll">
              <table class="mt">
                <thead><tr><th>{{ t('questionnaire.usageTab.owner') }}</th><th>{{ t('questionnaire.usageTab.kind') }}</th><th>{{ t('questionnaire.usage') }}</th></tr></thead>
                <tbody>
                  <tr v-for="owner in detail.usedBy" :key="`${owner.kind}${owner.id}${owner.usage}`" data-testid="q-used-by-row" v-bind="rowLink(ownerRoute(owner))">
                    <td><RouterLink class="link" :to="ownerRoute(owner)">{{ owner.name }}</RouterLink></td>
                    <td>{{ owner.kind === 'Community' ? t('questionnaire.usageTab.community') : t('questionnaire.usageTab.group') }}</td>
                    <td>{{ usageLabel(owner.usage) }}</td>
                  </tr>
                </tbody>
              </table>
            </div>
            <p class="ro">{{ t('questionnaire.usageTab.readOnly') }}</p>
          </div>
          <div class="tcard vcard" data-testid="q-versions">
            <div class="tsec"><h3>{{ t('questionnaire.versions.title') }}</h3></div>
            <div class="tscroll">
              <table class="mt">
                <thead><tr><th>{{ t('questionnaire.version') }}</th><th>{{ t('questionnaire.versions.uploaded') }}</th><th>{{ t('questionnaire.versions.by') }}</th><th>{{ t('questionnaire.status') }}</th><th>{{ t('questionnaire.versions.responses') }}</th><th /></tr></thead>
                <tbody>
                  <tr v-for="v in versions" :key="v.number" data-testid="q-version-row">
                    <td>{{ v.number }}</td><td>{{ date(v.uploadedOn) }}</td><td>{{ v.uploadedByName ?? '—' }}</td>
                    <td><span class="bd" :class="v.status === 'Active' ? 'ok' : 'off'">{{ v.status === 'Active' ? t('admin.chip.active') : t('questionnaire.versions.retired') }}</span></td>
                    <td>—</td>
                    <td><a class="link" :href="downloadUrl(detail.id, v.number)" download :aria-label="t('questionnaire.versions.download', { n: v.number })"><Icon name="download" size="18" /></a></td>
                  </tr>
                </tbody>
              </table>
            </div>
          </div>
        </template>
        <template #tab-concepts>
          <PreviewFrame testid="q-concepts-preview">
            <div class="tscroll">
              <table class="mt">
                <thead><tr><th>{{ t('questionnaire.concepts.code') }}</th><th>{{ t('questionnaire.concepts.system') }}</th><th>{{ t('questionnaire.concepts.display') }}</th><th>{{ t('questionnaire.concepts.item') }}</th></tr></thead>
                <tbody><tr><td>264149006</td><td>SNOMED CT</td><td>Cervical lymph node</td><td>site</td></tr><tr><td>33728-7</td><td>LOINC</td><td>Size.maximum dimension in Tumor</td><td>size</td></tr></tbody>
              </table>
            </div>
            <p>{{ t('questionnaire.concepts.note') }}</p>
          </PreviewFrame>
        </template>
      </AdminDetailTabs>
    </template>
  </AdminDetailPage>
</template>

<style scoped>
.ro { color: var(--text-3); font-size: 12.5px; margin: 8px 0 0; }
.vcard { margin-top: 14px; }
.vcard .tsec { border-bottom: 0; padding-bottom: 0; }
</style>
