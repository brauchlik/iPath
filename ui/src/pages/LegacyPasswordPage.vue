<script setup lang="ts">
import { nextTick, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import { completeLegacyPassword } from '../api/account';
import { errorMessageKey } from '../account/errorMessages';
import { currentLegacyStep, endLegacyStep } from '../account/legacyStep';
import { brokenRules } from '../account/passwordRules';
import { repeatProblem } from '../account/passwordRepeat';
import PasswordField from '../components/PasswordField.vue';
import PasswordRules from '../components/PasswordRules.vue';
import PublicLayout from '../components/PublicLayout.vue';
import NoticeBox from '../components/NoticeBox.vue';
import TextField from '../components/TextField.vue';
import { followAccountLanguage } from '../session/accountLanguage';
import { useSession } from '../session/useSession';

// Mockup 05, "Old weak password". The router opens this page only while the step is in memory.
const { t } = useI18n();
const router = useRouter();
const session = useSession();
const step = currentLegacyStep();

const account = ref(step?.account ?? '');
const password = ref('');
const repeat = ref('');
const showPassword = ref(false);
const repeatError = ref('');
const busy = ref(false);
const fieldError = ref('');
const failureKey = ref('');
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);

async function backToSignIn(noticeKey: string | null) {
  endLegacyStep(noticeKey);
  await router.replace('/login');
}

async function focusPassword() {
  await nextTick();
  document.getElementById('lp-password')?.focus();
}

async function focusRepeat() {
  await nextTick();
  document.getElementById('lp-repeat')?.focus();
}

async function submit() {
  if (!step) {
    await backToSignIn(null);
    return;
  }

  failureKey.value = '';
  repeatError.value = '';
  fieldError.value = !password.value
    ? 'error.Account.PasswordRequired'
    : brokenRules(step.rules, password.value).length > 0 ? 'error.Account.WeakPassword' : '';
  if (fieldError.value) {
    await focusPassword();
    return;
  }

  repeatError.value = repeatProblem(password.value, repeat.value);
  if (repeatError.value) {
    await focusRepeat();
    return;
  }

  busy.value = true;
  const result = await completeLegacyPassword({
    userId: step.userId,
    proof: step.proof,
    newPassword: password.value,
    rememberMe: step.rememberMe,
  });
  if (result.ok) {
    endLegacyStep();
    await session.refresh();
    await followAccountLanguage();
    busy.value = false;
    await router.replace('/');
    return;
  }

  busy.value = false;
  if (result.code === 'Account.InvalidToken') {
    await backToSignIn('account.legacy.expired');
    return;
  }

  if (result.status === 403) {
    await backToSignIn(errorMessageKey(result));
    return;
  }

  if (result.code === 'Account.WeakPassword' || result.code === 'Account.PasswordRequired') {
    fieldError.value = errorMessageKey(result);
    await focusPassword();
    return;
  }

  failureKey.value = errorMessageKey(result);
  await nextTick();
  notice.value?.focus();
}
</script>

<template>
  <PublicLayout card="narrow" hide-register>
    <form class="stack" novalidate data-testid="legacy-step" @submit.prevent="submit">
      <div class="big-ic" aria-hidden="true">↪</div>
      <h1 tabindex="-1">{{ step?.reason === 'PasswordReset' ? t('account.legacy.resetTitle') : t('account.legacy.title') }}</h1>
      <p class="sub">{{ step?.reason === 'PasswordReset' ? t('account.legacy.resetSubtitle') : t('account.legacy.subtitle') }}</p>
      <NoticeBox ref="notice" :visible="failureKey !== ''">
        <span>{{ failureKey ? t(failureKey) : '' }}</span>
      </NoticeBox>
      <TextField id="lp-account" v-model="account" :label="t('account.legacy.account')" autocomplete="username" readonly />
      <PasswordField
        id="lp-password" v-model="password" v-model:visible="showPassword" :label="t('account.legacy.newPassword')"
        autocomplete="new-password" :rules="step?.rules ?? null" rules-below controls="lp-repeat" :error="fieldError ? t(fieldError) : ''"
      />
      <PasswordField
        id="lp-repeat" v-model="repeat" v-model:visible="showPassword" :label="t('account.password.repeat')"
        autocomplete="new-password" no-toggle :error="repeatError ? t(repeatError) : ''"
      />
      <PasswordRules v-if="step?.rules" id="lp-password-rules" :rules="step.rules" :value="password" />
      <p class="hintline">{{ t('account.legacy.shortTime') }}</p>
      <div class="grow" />
      <button class="btn legacy-submit" type="submit" :disabled="busy">
        {{ busy ? t('account.legacy.saving') : t('account.legacy.submit') }}
      </button>
      <p class="alt">
        <button type="button" class="linkbtn" @click="backToSignIn(null)">{{ t('account.legacy.cancel') }}</button>
      </p>
    </form>
  </PublicLayout>
</template>
