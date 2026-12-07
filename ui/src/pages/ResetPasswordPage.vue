<script setup lang="ts">
import { nextTick, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { resetPassword } from '../api/account';
import { errorMessageKey } from '../account/errorMessages';
import { consumeLinkParams, type LinkParams } from '../account/linkFragment';
import { brokenRules } from '../account/passwordRules';
import { repeatProblem } from '../account/passwordRepeat';
import { usePasswordRules } from '../account/usePasswordRules';
import NoticeBox from '../components/NoticeBox.vue';
import PasswordField from '../components/PasswordField.vue';
import PasswordRules from '../components/PasswordRules.vue';
import PublicLayout from '../components/PublicLayout.vue';
import Icon from '../components/Icon.vue';

type State = 'form' | 'done' | 'invalid' | 'incomplete';

const { t } = useI18n();
const { rules } = usePasswordRules();
const state = ref<State>('form');
const password = ref('');
const repeat = ref('');
const showPassword = ref(false);
const repeatError = ref('');
const busy = ref(false);
const fieldError = ref('');
const failureKey = ref('');
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);
const heading = ref<HTMLElement | null>(null);

// Taken from the address once and kept in memory only, so a weak password can be retried without the link in the history.
let link: LinkParams | null = null;

onMounted(async () => {
  link = consumeLinkParams();
  if (!link) {
    state.value = 'incomplete';
    await nextTick();
    heading.value?.focus();
  }
});

async function submit() {
  if (!link) {
    return;
  }

  failureKey.value = '';
  repeatError.value = '';
  fieldError.value = !password.value
    ? 'error.Account.PasswordRequired'
    : rules.value && brokenRules(rules.value, password.value).length > 0 ? 'error.Account.WeakPassword' : '';
  if (fieldError.value) {
    await nextTick();
    document.getElementById('rp-password')?.focus();
    return;
  }

  repeatError.value = repeatProblem(password.value, repeat.value);
  if (repeatError.value) {
    await nextTick();
    document.getElementById('rp-repeat')?.focus();
    return;
  }

  busy.value = true;
  const result = await resetPassword({ userId: link.userId, token: link.token, newPassword: password.value });
  busy.value = false;
  if (result.ok) {
    link = null;
    password.value = '';
    repeat.value = '';
    state.value = 'done';
    await nextTick();
    heading.value?.focus();
    return;
  }

  if (result.code === 'Account.InvalidToken' || (result.status === 400 && result.code === null)) {
    link = null;
    state.value = 'invalid';
    await nextTick();
    heading.value?.focus();
    return;
  }

  if (result.code === 'Account.WeakPassword' || result.code === 'Account.PasswordRequired') {
    fieldError.value = errorMessageKey(result);
    await nextTick();
    document.getElementById('rp-password')?.focus();
    return;
  }

  failureKey.value = errorMessageKey(result);
  await nextTick();
  notice.value?.focus();
}
</script>

<template>
  <PublicLayout card="narrow" hide-register>
    <form v-if="state === 'form'" class="stack" novalidate @submit.prevent="submit">
      <div class="big-ic" aria-hidden="true">↪</div>
      <h1 tabindex="-1">{{ t('account.reset.title') }}</h1>
      <p class="sub">{{ t('account.reset.subtitle') }}</p>
      <NoticeBox ref="notice" :visible="failureKey !== ''">
        <span>{{ failureKey ? t(failureKey) : '' }}</span>
      </NoticeBox>
      <PasswordField
        id="rp-password" v-model="password" v-model:visible="showPassword" :label="t('account.reset.newPassword')"
        autocomplete="new-password" :rules="rules" rules-below controls="rp-repeat" :error="fieldError ? t(fieldError) : ''"
      />
      <PasswordField
        id="rp-repeat" v-model="repeat" v-model:visible="showPassword" :label="t('account.password.repeat')"
        autocomplete="new-password" no-toggle :error="repeatError ? t(repeatError) : ''"
      />
      <PasswordRules v-if="rules" id="rp-password-rules" :rules="rules" :value="password" />
      <div class="grow" />
      <button class="btn" type="submit" :disabled="busy">{{ busy ? t('account.reset.saving') : t('account.reset.submit') }}</button>
    </form>
    <div v-else class="stack" aria-live="polite" :data-testid="`reset-${state}`">
      <template v-if="state === 'done'">
        <div class="big-ic" aria-hidden="true"><Icon name="check_circle" size="30" /></div>
        <h1 ref="heading" tabindex="-1">{{ t('account.reset.doneTitle') }}</h1>
        <p class="sub">{{ t('account.reset.doneText') }}</p>
        <div class="grow" />
        <RouterLink class="btn" to="/login">{{ t('account.reset.signIn') }}</RouterLink>
      </template>
      <template v-else>
        <div class="big-ic" aria-hidden="true">!</div>
        <h1 ref="heading" tabindex="-1">{{ state === 'invalid' ? t('account.reset.invalidTitle') : t('account.reset.incompleteTitle') }}</h1>
        <p class="sub">{{ state === 'invalid' ? t('account.reset.invalidText') : t('account.reset.incompleteText') }}</p>
        <div class="grow" />
        <RouterLink class="btn" to="/account/forgot-password">{{ t('account.reset.newLink') }}</RouterLink>
        <p class="alt"><RouterLink to="/login">{{ t('account.forgot.backToSignIn') }}</RouterLink></p>
      </template>
    </div>
  </PublicLayout>
</template>
