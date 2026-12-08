<script setup lang="ts">
import { onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { deleteGroupSubscription, getGroupSubscriptions, putGroupSubscription } from '../api/notifications';
import type { GroupSubscription } from '../api/types';
import { defaultValueSet, ensureTitles, labelOf } from '../content/valueSets';
import BodySiteChips from '../questionnaires/BodySiteChips.vue';
import CaseTypeChecks from './CaseTypeChecks.vue';
import ModalDialog from './ModalDialog.vue';

// NOTIF1: what one group tells me: the sources, the body-site filter (my default or an own list) and the daily summary. Save saves at once and closes
// the dialog (as the membership dialog does). The one reusable dialog: the group page and the "My notification settings" page open this one.
const props = defineProps<{ groupId: string; groupName: string }>();
const emit = defineEmits<{ close: []; saved: [] }>();
const { t, locale } = useI18n();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const item = ref<GroupSubscription | null>(null);
const newCase = ref(true);
const anyComment = ref(false);
const myComment = ref(true);
const useProfile = ref(true);
const codes = ref<string[]>([]);
const caseTypes = ref<string[]>([]);
const summary = ref(false);
const saving = ref(false);
const failed = ref(false);
const topography = defaultValueSet.topography;

async function load() {
  const result = await getGroupSubscriptions();
  const found = result.ok ? result.data.find((s) => s.groupId === props.groupId) : undefined;
  if (!found) {
    status.value = 'error';
    return;
  }

  item.value = found;
  newCase.value = found.sources.newCase;
  anyComment.value = found.sources.commentOnAnyCase;
  myComment.value = found.sources.commentOnMyCase;
  useProfile.value = found.useProfileFilter;
  codes.value = [...found.filterCodes];
  caseTypes.value = [...found.caseTypes];
  summary.value = found.dailySummary;
  status.value = 'ready';
}

// What the filter is now, as the form shows it: the default list read-only, or the own list.
const shownCodes = () => (useProfile.value ? item.value?.effectiveFilterCodes ?? [] : codes.value);
watch(() => [item.value, codes.value, useProfile.value, locale.value] as const, () => void ensureTitles(topography, locale.value, shownCodes()), { deep: true });

async function save(close: () => void) {
  saving.value = true;
  failed.value = false;
  const result = await putGroupSubscription(props.groupId, {
    sources: { newCase: newCase.value, commentOnAnyCase: anyComment.value, commentOnMyCase: myComment.value },
    useProfileFilter: useProfile.value,
    filterCodes: codes.value,
    caseTypes: caseTypes.value,
    dailySummary: summary.value,
  });
  saving.value = false;
  if (!result.ok) {
    failed.value = true;
    return;
  }

  emit('saved');
  close();
}

async function reset(close: () => void) {
  saving.value = true;
  failed.value = false;
  const result = await deleteGroupSubscription(props.groupId);
  saving.value = false;
  if (!result.ok) {
    failed.value = true;
    return;
  }

  emit('saved');
  close();
}

onMounted(load);
</script>

<template>
  <ModalDialog :title="t('notif.dialog.title')" @close="emit('close')">
    <p class="gname" data-testid="sub-group-name">{{ groupName }}</p>
    <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <p v-else-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <form v-else-if="item" class="subform" data-testid="subscription-dialog" @submit.prevent>
      <fieldset>
        <legend>{{ t('notif.sources') }}</legend>
        <label class="check"><input v-model="newCase" type="checkbox" data-testid="sub-new-case"> {{ t('notif.source.newCase') }}</label>
        <label class="check"><input v-model="anyComment" type="checkbox" data-testid="sub-any-comment"> {{ t('notif.source.commentOnAnyCase') }}</label>
        <label class="check"><input v-model="myComment" type="checkbox" data-testid="sub-my-comment"> {{ t('notif.source.commentOnMyCase') }}</label>
      </fieldset>
      <fieldset>
        <legend>{{ t('notif.bodySite') }}</legend>
        <label class="check"><input v-model="useProfile" type="radio" :value="true" name="sub-filter" data-testid="sub-use-default"> {{ t('notif.useDefault') }}</label>
        <div v-if="useProfile" class="chipsel ro" data-testid="sub-default-codes">
          <span v-for="code in item.effectiveFilterCodes" :key="code" class="c">{{ labelOf(topography, locale, code) }}</span>
          <span v-if="item.effectiveFilterCodes.length === 0" class="sub">{{ t('notif.defaultEmpty') }}</span>
        </div>
        <label class="check"><input v-model="useProfile" type="radio" :value="false" name="sub-filter" data-testid="sub-use-own"> {{ t('notif.useOwn') }}</label>
        <BodySiteChips v-if="!useProfile" v-model="codes" input-id="sub-sites" />
        <p class="hint" data-testid="sub-filter-hint">{{ shownCodes().length > 0 ? t('notif.hint.filterSet') : t('notif.hint.noFilter') }}</p>
      </fieldset>
      <fieldset>
        <legend>{{ t('notif.caseType') }}</legend>
        <CaseTypeChecks v-if="useProfile" :model-value="item.effectiveCaseTypes" :group-types="item.groupCaseTypes" readonly testid="sub-default-case-types" />
        <CaseTypeChecks v-else v-model="caseTypes" :group-types="item.groupCaseTypes" testid="sub-case-types" />
        <p class="hint" data-testid="sub-case-type-hint">{{ (useProfile ? item.effectiveCaseTypes : caseTypes).length > 0 ? t('notif.hint.caseTypeSet') : t('notif.hint.noCaseTypeFilter') }}</p>
      </fieldset>
      <fieldset>
        <legend>{{ t('notif.summaryTitle') }}</legend>
        <label class="check"><input v-model="summary" type="checkbox" data-testid="sub-summary"> {{ t('notif.summaryLabel') }}</label>
      </fieldset>
      <p v-if="failed" class="note bad" role="alert">{{ t('notif.saveFailed') }}</p>
    </form>
    <template #footer="{ close }">
      <button v-if="status === 'ready' && item && !item.isDefault" type="button" class="sbtn" :disabled="saving" data-testid="sub-reset" @click="reset(close)">{{ t('notif.reset') }}</button>
      <button type="button" class="sbtn" data-testid="sub-cancel" @click="close()">{{ t('common.cancel') }}</button>
      <button type="button" class="sbtn pri" :disabled="saving || status !== 'ready'" data-testid="sub-save" @click="save(close)">{{ t('common.save') }}</button>
    </template>
  </ModalDialog>
</template>

<style scoped>
.gname { margin: 0 0 12px; font-weight: 600; overflow-wrap: anywhere; }
.subform fieldset { border: 0; padding: 0; margin: 0 0 14px; }
.subform legend { font-size: 11px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); margin-bottom: 6px; padding: 0; }
.subform .check { display: flex; align-items: center; gap: 6px; margin: 4px 0; font-size: 14px; }
.chipsel.ro { display: flex; flex-wrap: wrap; gap: 6px; margin: 2px 0 6px 22px; }
.chipsel.ro .c { background: var(--accent-soft); color: var(--accent); border-radius: 12px; padding: 2px 9px; font-size: 12.5px; }
.hint { font-size: 12.5px; color: var(--text-3); margin: 6px 0 0; }
</style>
