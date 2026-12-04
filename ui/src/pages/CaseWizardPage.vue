<script setup lang="ts">
import { ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { getCase, getGroup } from '../api/content';
import type { CaseDetails, GroupDetails } from '../api/types';
import { loadOutcome } from '../content/loadOutcome';
import { useGroups } from '../content/useGroups';
import { pageTitle } from '../session/pageTitle';
import { useSession } from '../session/useSession';
import CaseWizard from '../components/CaseWizard.vue';
import NotFoundPage from './NotFoundPage.vue';

// The case wizard (WIZ3, one for every group): /groups/:groupId/new starts, /cases/:caseId/wizard continues a draft (the list's draft row links
// there). This page loads the group and the draft; the wizard is components/CaseWizard.vue.
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const session = useSession();
const { activeGroupId } = useGroups();

const status = ref<'loading' | 'ready' | 'notFound' | 'error'>('loading');
const wizard = ref<{ group: GroupDetails; draft: CaseDetails | null } | null>(null);
const startedId = ref<string | null>(null);
const errorKey = ref('');

async function load() {
  status.value = 'loading';
  wizard.value = null;
  if (route.params.caseId) {
    const result = await getCase(String(route.params.caseId));
    if (!result.ok) return fail(result);
    const c = result.data;
    if (c.state !== 'Draft' || !c.can.discard) {
      await router.replace(`/cases/${c.id}`);
      return;
    }

    const group = await getGroup(c.groupId);
    if (!group.ok) return fail(group);
    wizard.value = { group: group.data, draft: c };
  } else {
    const group = await getGroup(String(route.params.groupId));
    if (!group.ok) return fail(group);
    if (!group.data.access.canStartCase) {
      status.value = 'notFound';
      return;
    }

    wizard.value = { group: group.data, draft: null };
  }

  activeGroupId.value = wizard.value.group.id;
  pageTitle.value = { key: 'shell.wizard.pageTitle' };
  status.value = 'ready';
}

async function fail(failure: { status: number; code: string | null }) {
  const outcome = loadOutcome(failure);
  if (outcome.kind === 'signedOut') {
    await session.refresh();
    await router.replace('/login');
  } else if (outcome.kind === 'notFound') {
    status.value = 'notFound';
    pageTitle.value = { key: 'common.notFound.title' };
  } else {
    errorKey.value = outcome.messageKey;
    status.value = 'error';
  }
}

watch(() => [route.params.groupId, route.params.caseId], () => {
  // The address changes from /new to /cases/:id/wizard when the draft is created; that is the same wizard.
  if (route.params.caseId && route.params.caseId === startedId.value) return;
  void load();
}, { immediate: true });
</script>

<template>
  <NotFoundPage v-if="status === 'notFound'" />
  <div v-else class="wizard" data-testid="wizard">
    <p v-if="status === 'loading'" class="sub page-wide" aria-busy="true">{{ t('common.loading') }}</p>
    <div v-else-if="status === 'error'" class="page-wide">
      <h1 tabindex="-1">{{ t('shell.wizard.pageTitle') }}</h1>
      <div class="note bad" role="alert">{{ t(errorKey) }}</div>
      <button type="button" class="sbtn" @click="load">{{ t('shell.retry') }}</button>
    </div>
    <CaseWizard v-else-if="wizard" :group="wizard.group" :draft="wizard.draft" @created="(id) => (startedId = id)" />
  </div>
</template>
