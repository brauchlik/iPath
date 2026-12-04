<script setup lang="ts">
import { nextTick, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { confirmEmail } from '../api/account';
import { errorMessageKey } from '../account/errorMessages';
import { consumeLinkParams } from '../account/linkFragment';
import PublicLayout from '../components/PublicLayout.vue';
import Icon from '../components/Icon.vue';

type Outcome = 'confirmed' | 'invalid' | 'failed';
type State = 'checking' | 'incomplete' | Outcome;

const { t } = useI18n();
const state = ref<State>('checking');
const failureKey = ref('');
const heading = ref<HTMLElement | null>(null);

// The link is used once; the outcome (never the token) stays in the history entry, so Back and Reload show it again.
function keptOutcome(): { outcome: Outcome; failureKey: string } | null {
  const kept = window.history.state?.confirmOutcome;
  return kept && ['confirmed', 'invalid', 'failed'].includes(kept.outcome)
    ? { outcome: kept.outcome, failureKey: typeof kept.failureKey === 'string' ? kept.failureKey : '' }
    : null;
}

function keepOutcome(outcome: Outcome) {
  window.history.replaceState({ ...window.history.state, confirmOutcome: { outcome, failureKey: failureKey.value } }, '');
}

onMounted(async () => {
  const link = consumeLinkParams();
  const kept = link ? null : keptOutcome();
  if (kept) {
    failureKey.value = kept.failureKey;
    state.value = kept.outcome;
  } else if (!link) {
    state.value = 'incomplete';
  } else {
    const result = await confirmEmail(link);
    if (result.ok) {
      state.value = 'confirmed';
    } else if (result.code === 'Account.InvalidToken' || (result.status === 400 && result.code === null)) {
      state.value = 'invalid';
    } else {
      failureKey.value = errorMessageKey(result);
      state.value = 'failed';
    }
    keepOutcome(state.value);
  }

  await nextTick();
  heading.value?.focus();
});
</script>

<template>
  <PublicLayout card="narrow">
    <div class="stack" aria-live="polite">
      <template v-if="state === 'checking'">
        <div class="big-ic" aria-hidden="true"><Icon name="mail" size="30" /></div>
        <h1>{{ t('account.confirm.checking') }}</h1>
      </template>
      <template v-else-if="state === 'confirmed'">
        <div class="big-ic" aria-hidden="true"><Icon name="check_circle" size="30" /></div>
        <h1 ref="heading" tabindex="-1">{{ t('account.confirm.confirmedTitle') }}</h1>
        <p class="sub">{{ t('account.confirm.confirmedText') }}</p>
        <div class="grow" />
        <RouterLink class="btn" to="/login">{{ t('account.confirm.signIn') }}</RouterLink>
      </template>
      <template v-else-if="state === 'invalid'">
        <div class="big-ic" aria-hidden="true">!</div>
        <h1 ref="heading" tabindex="-1">{{ t('account.confirm.invalidTitle') }}</h1>
        <p class="sub">{{ t('account.confirm.invalidText') }}</p>
        <div class="grow" />
        <RouterLink class="btn" to="/login">{{ t('account.confirm.signIn') }}</RouterLink>
        <p class="alt"><RouterLink to="/account/check-mail">{{ t('account.confirm.newLink') }}</RouterLink></p>
      </template>
      <template v-else-if="state === 'incomplete'">
        <div class="big-ic" aria-hidden="true">!</div>
        <h1 ref="heading" tabindex="-1">{{ t('account.confirm.incompleteTitle') }}</h1>
        <p class="sub">{{ t('account.confirm.incompleteText') }}</p>
        <div class="grow" />
        <RouterLink class="btn ghost" to="/login">{{ t('account.confirm.signIn') }}</RouterLink>
      </template>
      <template v-else>
        <div class="big-ic" aria-hidden="true">!</div>
        <h1 ref="heading" tabindex="-1">{{ t('account.confirm.failedTitle') }}</h1>
        <p class="sub">{{ t(failureKey || 'common.error.generic') }}</p>
        <div class="grow" />
        <RouterLink class="btn ghost" to="/login">{{ t('account.confirm.signIn') }}</RouterLink>
      </template>
    </div>
  </PublicLayout>
</template>
