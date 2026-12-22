<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import type { BodySiteQualifierAxis, CaseDetails, CaseResponseRow } from '../api/types';
import { getBodySiteQualifiers } from '../api/content';
import { caseTypeKey } from '../content/caseTypes';
import { legacyHtmlToText } from '../content/legacyText';
import { ensureTitles, labelOf } from '../content/valueSets';
import { qualifierDisplay } from '../content/bodySiteQualifiers';
import { sanitizeLegacyHtml } from '../content/sanitize';
import { formText } from '../questionnaires/formText';
import CaseFormText from './CaseFormText.vue';
import LinkedText from './LinkedText.vue';
import Icon from './Icon.vue';

// "The paper" (the maintainer's finding 4): the clinical facts first, then the description, set like a document. Read-only.
// An expandable container: one line (the first line of the description) when closed, everything when open, and the button
// folds it again. `collapsed` is where it starts (closed while an image is open in the case page).
const props = defineProps<{ details: CaseDetails; headingId: string; collapsed?: boolean; formRows?: readonly CaseResponseRow[] }>();
const { t, locale } = useI18n();
const open = ref(!props.collapsed);
watch(() => props.collapsed, (collapsed) => {
  open.value = !collapsed;
});
// K1c: the body site shows its name from the topography value set of the case's group (the code alone when the server holds none).
const topographySet = computed(() => props.details.valueSets?.effectiveTopography);
const qualifierAxes = ref<BodySiteQualifierAxis[]>([]);
let qualifierRequest = 0;
async function loadQualifiers() {
  const mine = ++qualifierRequest;
  const site = props.details.bodySiteCode;
  if (!site) { qualifierAxes.value = []; return; }
  const result = await getBodySiteQualifiers(props.details.groupId, site, locale.value);
  if (mine === qualifierRequest) qualifierAxes.value = result.ok ? result.data : [];
}
watch([() => props.details.bodySiteCode, () => props.details.groupId, locale], () => {
  if (props.details.bodySiteCode) void ensureTitles(topographySet.value, locale.value, [props.details.bodySiteCode]);
  void loadQualifiers();
}, { immediate: true });
// W1: with a form that has answers, the free text follows the form text as the sender's comment (mockup 09).
const hasFormText = computed(() =>
  (props.formRows ?? []).some((row) => formText(row, locale.value, { yes: t('questionnaire.text.yes'), no: t('questionnaire.text.no'), attachment: t('questionnaire.text.attachment') }).count > 0),
);

// LegacyHtml is the server's sanitised HTML (api-for-ui.md §7.4); it goes through the same allow-list again here.
const legacyHtml = computed(() =>
  props.details.descriptionFormat === 'LegacyHtml' && props.details.description ? sanitizeLegacyHtml(props.details.description) : '',
);
const firstLine = computed(() => {
  const text = props.details.descriptionFormat === 'LegacyHtml' ? legacyHtmlToText(props.details.description ?? '') : (props.details.description ?? '');
  return text.split(/\r?\n/).find((line) => line.trim() !== '')?.trim() ?? '';
});
const caseType = computed(() => {
  const code = props.details.caseType;
  if (!code) return null;
  const key = caseTypeKey(code);
  return key ? t(key) : code;
});
</script>

<template>
  <section class="paper" :class="{ closed: !open }" data-testid="case-clinical">
    <h2 :id="headingId" class="paper-h">
      <button type="button" class="fold" :aria-expanded="open" data-testid="show-description" @click="open = !open">
        <Icon :name="open ? 'expand_more' : 'chevron_right'" size="18" /> {{ t('shell.case.description') }}<span v-if="!open && firstLine" class="first-line"> · {{ firstLine }}</span>
      </button>
    </h2>
    <template v-if="open">
      <dl v-if="details.bodySiteCode || caseType" class="clinical-facts">
        <div v-if="details.bodySiteCode"><dt>{{ t('shell.case.bodySite') }}</dt><dd>{{ labelOf(topographySet, locale, details.bodySiteCode) }}<template v-for="q in details.bodySiteQualifiers ?? []" :key="q.axis"> · {{ qualifierDisplay(qualifierAxes.find((a) => a.axis === q.axis), q) }}</template></dd></div>
        <div v-if="caseType"><dt>{{ t('shell.case.caseType') }}</dt><dd>{{ caseType }}</dd></div>
      </dl>
      <CaseFormText v-if="hasFormText" :rows="formRows ?? []" />
      <p v-if="hasFormText && details.description" class="freelbl" data-testid="sender-comment-label">{{ t('shell.case.senderComment') }}</p>
      <template v-if="details.description">
        <!-- eslint-disable-next-line vue/no-v-html -- sanitised twice: by the server and by sanitizeLegacyHtml -->
        <div v-if="details.descriptionFormat === 'LegacyHtml'" class="desc legacy" data-testid="description" v-html="legacyHtml" />
        <p v-else class="desc plain" data-testid="description"><LinkedText :text="details.description" /></p>
      </template>
      <p v-else-if="!hasFormText" class="muted">{{ t('shell.case.noDescription') }}</p>
    </template>
  </section>
</template>
