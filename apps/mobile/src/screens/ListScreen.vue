<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import CaseList from '@ui/components/CaseList.vue';
import type { ListKind } from '@ui/content/caseList';
import { useGroups } from '@ui/content/useGroups';
import { data } from '../data';
import { manager } from '../services';

// The three lists (a group, new comments, new cases) are the shared CaseList with the phone row layout; its pages come through the data layer.
const props = defineProps<{ kind: ListKind; groupId?: string }>();
const { t } = useI18n();
const { groups } = useGroups();

const title = computed(() => {
  if (props.kind === 'newComments') return t('mobile.list.newComments');
  if (props.kind === 'newCases') return t('mobile.list.newCases');
  return groups.value?.find((g) => g.id === props.groupId)?.name ?? '';
});
</script>

<template>
  <main class="m-page" data-testid="list-screen">
    <h1 class="m-title" data-testid="list-title">{{ title }}</h1>
    <CaseList :key="manager.refreshTick.value" :kind="kind" :group-id="groupId ?? null" :loader="data.cases" phone-layout no-drafts />
    <p v-if="data.olderNeedsConnection.value" class="m-note-end" data-testid="older-needs-connection">{{ t('mobile.offline.olderNeedConnection') }}</p>
  </main>
</template>
