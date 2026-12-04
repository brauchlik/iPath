<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import type { ListKind } from '../content/caseList';
import AppShell from '../components/AppShell.vue';
import CaseList from '../components/CaseList.vue';

// New cases, New comments and My cases: the one CaseList over all of the caller's groups, each with its base filter on the server.
const props = defineProps<{ mode: Exclude<ListKind, 'group'> }>();
const { t } = useI18n();
const router = useRouter();
const title = computed(() => t({ newCases: 'shell.nav.newCases', newComments: 'shell.nav.newComments', mine: 'shell.nav.myCases' }[props.mode]));
</script>

<template>
  <AppShell>
    <main class="page-wide">
      <h1 tabindex="-1">{{ title }}</h1>
      <CaseList :kind="mode" @not-found="router.replace('/')">
        <template #empty>
          <span data-testid="across-empty">{{ t('shell.across.empty') }}</span>
        </template>
      </CaseList>
    </main>
  </AppShell>
</template>
