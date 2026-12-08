<script setup lang="ts">
import { nextTick, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { confirmEmail, confirmEmailChange } from '../api/account';
import { errorMessageKey } from '../account/errorMessages';
import { consumeLinkParams } from '../account/linkFragment';
import PublicLayout from '../components/PublicLayout.vue';
import Icon from '../components/Icon.vue';

type Outcome = 'confirmed' | 'invalid' | 'failed';
type State = 'checking' | 'incomplete' | Outcome;

const { t } = useI18n();
const state = ref<State>('checking');
const failureKey = ref('');
// EMAIL3: the same page confirms a new address (the link carries it); its texts say so, and nothing here signs anyone in.
const addressChange = ref(false);
const heading = ref<HTMLElement | null>(null);

// The link is used once; the outcome (never the token) stays in the history entry, so Back and Reload show it again.
function keptOutcome(): { outcome: Outcome; failureKey: string; addressChange: boolean } | null {
  const kept = window.history.state?.confirmOutcome;
  return kept && ['confirmed', 'invalid', 'failed'].includes(kept.outcome)
    ? { outcome: kept.outcome, failureKey: typeof kept.failureKey === 'string' ? kept.failureKey : '', addressChange: kept.addressChange === true }
    : null;
}

function keepOutcome(outcome: Outcome) {
  window.history.replaceState({ ...window.history.state, confirmOutcome: { outcome, failureKey: failureKey.value, addressChange: addressChange.value } }, '');
}

onMounted(async () => {
  const link = consumeLinkParams();
  const kept = link ? null : keptOutcome();
  if (kept) {
    failureKey.value = kept.failureKey;
    addressChange.value = kept.addressChange;
    state.value = kept.outcome;
  } else if (!link) {
    state.value = 'incomplete';
  } else {
    addressChange.value = link.email !== undefined;
    const result = link.email !== undefined ? await confirmEmailChange({ ...link, email: link.email }) : await confirmEmail(link);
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
        <h1 ref="heading" tabindex="-1">{{ t(addressChange ? 'account.confirm.changedTitle' : 'account.confirm.confirmedTitle') }}</h1>
        <p class="sub">{{ t(addressChange ? 'account.confirm.changedText' : 'account.confirm.confirmedText') }}</p>
        <div class="grow" />
        <RouterLink class="btn" to="/login">{{ t('account.confirm.signIn') }}</RouterLink>
      </template>
      <template v-else-if="state === 'invalid'">
        <div class="big-ic" aria-hidden="true">!</div>
        <h1 ref="heading" tabindex="-1">{{ t('account.confirm.invalidTitle') }}</h1>
        <p class="sub">{{ t(addressChange ? 'account.confirm.changeInvalidText' : 'account.confirm.invalidText') }}</p>
        <div class="grow" />
        <RouterLink class="btn" to="/login">{{ t('account.confirm.signIn') }}</RouterLink>
        <p v-if="!addressChange" class="alt"><RouterLink to="/account/check-mail">{{ t('account.confirm.newLink') }}</RouterLink></p>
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
