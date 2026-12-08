<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import { getMyHiddenCases } from '../api/content';
import type { HiddenCase } from '../api/types';
import { errorMessageKey } from '../account/errorMessages';
import { useGroups } from '../content/useGroups';
import { useRowLink } from '../content/useRowLink';
import { formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { pageTitle } from '../session/pageTitle';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';
import Icon from '../components/Icon.vue';

// "My drafts & unpublished": the caller's own drafts and unpublished cases in all groups, and nobody else's, marked with
// an icon each (mockup 01 v2). A draft opens on its case page in the edit form (WIZ4b; the page has "Continue in the wizard"), an unpublished case on its case page.
const { t, locale } = useI18n();
const router = useRouter();
const rowLink = useRowLink();
const session = useSession();
const { refreshCounts } = useGroups();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const errorKey = ref('');
const cases = ref<HiddenCase[]>([]);
const linkOf = (item: HiddenCase) => (item.state === 'Draft' ? `/cases/${item.id}?edit=1` : `/cases/${item.id}`);

onMounted(async () => {
  pageTitle.value = { key: 'shell.drafts.title' };
  const result = await getMyHiddenCases();
  if (!result.ok) {
    if (result.status === 401) {
      await session.refresh();
      await router.replace('/login');
      return;
    }

    errorKey.value = errorMessageKey(result);
    status.value = 'error';
    return;
  }

  cases.value = result.data;
  status.value = 'ready';
  void refreshCounts();
});
</script>

<template>
  <AppShell>
    <main class="page-wide">
      <h1 tabindex="-1">{{ t('shell.drafts.title') }}</h1>
      <p class="sub">{{ t('shell.drafts.intro') }}</p>
      <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <div v-else-if="status === 'error'" class="note bad" role="alert">{{ t(errorKey) }}</div>
      <p v-else-if="cases.length === 0" class="empty" data-testid="drafts-empty">{{ t('shell.drafts.empty') }}</p>
      <ul v-else class="draftlist" data-testid="drafts-list">
        <li v-for="item in cases" :key="item.id" :data-case="item.id" v-bind="rowLink(linkOf(item))">
          <span
            class="sti" :class="{ warn: item.state === 'Unpublished' }" role="img"
            :title="t(item.state === 'Draft' ? 'shell.drafts.draftTip' : 'shell.drafts.unpublishedTip')"
            :aria-label="t(item.state === 'Draft' ? 'shell.drafts.draftTip' : 'shell.drafts.unpublishedTip')"
            :data-testid="item.state === 'Draft' ? 'icon-draft' : 'icon-unpublished'"
          ><Icon :name="item.state === 'Draft' ? 'edit' : 'visibility_off'" size="18" /></span>
          <span>
            <RouterLink class="link" :to="linkOf(item)">{{ item.title || t('shell.wizard.untitled') }}</RouterLink>
            <small>{{ item.groupName }}</small>
          </span>
          <time :datetime="item.enteredOn">{{ formatShortDate(item.enteredOn, locale as Locale) }}</time>
        </li>
      </ul>
    </main>
  </AppShell>
</template>
