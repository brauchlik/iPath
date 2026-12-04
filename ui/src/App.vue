<script setup lang="ts">
import { nextTick, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute } from 'vue-router';
import ReadOnlyBand from './components/ReadOnlyBand.vue';
import StepUpDialog from './components/StepUpDialog.vue';
import UpdateBar from './components/UpdateBar.vue';
import UpdateNotice from './components/UpdateNotice.vue';
import TermsGate from './components/TermsGate.vue';
import { stepUpState } from './account/stepUp';
import { updateNotice } from './session/updateReload';
import { pageTitle } from './session/pageTitle';
import { useSession } from './session/useSession';
import { usePollSystemStatus } from './session/useSystemStatus';

const { t, locale } = useI18n();
const route = useRoute();
const { me, termsGate } = useSession();
usePollSystemStatus();

watch(() => route.fullPath, () => {
  pageTitle.value = null;
});

watch(
  [() => route.meta.titleKey, locale, pageTitle],
  ([titleKey, , own]) => {
    const page = own ? ('text' in own ? own.text : t(own.key)) : titleKey ? t(titleKey) : null;
    document.title = page ? t('common.pageTitle.template', { page }) : t('common.brand');
  },
  { immediate: true },
);

// After a page change, move focus to the new page's heading so keyboard and screen reader users start there.
// Signing in or out on / swaps the view without a route change, so the session counts as a change too. Visible only:
// on the phone landing the sign-in form (and its h1) is hidden.
watch(
  [() => route.fullPath, me, () => route.path, () => route.matched.at(-1)?.path],
  async ([, user, path, pattern], before) => {
    if (before === undefined) return;
    if (route.meta.focusOnQueryChange === false && path === before[2] && user === before[1]) return;
    if (route.meta.focusOnStep === false && pattern === before[3] && user === before[1]) return;
    await nextTick();
    [...document.querySelectorAll<HTMLElement>('h1[tabindex="-1"]')].find((h) => h.getClientRects().length > 0)?.focus();
  },
);
</script>

<template>
  <ReadOnlyBand />
  <UpdateBar />
  <UpdateNotice v-if="updateNotice" />
  <TermsGate v-else-if="termsGate" />
  <RouterView v-else />
  <StepUpDialog v-if="stepUpState.open" />
</template>
