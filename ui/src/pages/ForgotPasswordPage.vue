<script setup lang="ts">
import { nextTick, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { forgotPassword } from '../api/account';
import { errorMessageKey } from '../account/errorMessages';
import NoticeBox from '../components/NoticeBox.vue';
import PublicLayout from '../components/PublicLayout.vue';
import TextField from '../components/TextField.vue';
import Icon from '../components/Icon.vue';

const { t } = useI18n();
const email = ref('');
const busy = ref(false);
const sent = ref(false);
const fieldError = ref('');
const failureKey = ref('');
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);
const heading = ref<HTMLElement | null>(null);

async function submit() {
  failureKey.value = '';
  fieldError.value = email.value.trim() ? '' : 'common.field.required';
  if (fieldError.value) {
    await nextTick();
    document.getElementById('fp-email')?.focus();
    return;
  }

  busy.value = true;
  const result = await forgotPassword(email.value.trim());
  busy.value = false;
  if (result.ok) {
    sent.value = true;
    await nextTick();
    heading.value?.focus();
    return;
  }

  if (result.code === 'Account.InvalidEmail') {
    fieldError.value = errorMessageKey(result);
    await nextTick();
    document.getElementById('fp-email')?.focus();
    return;
  }

  failureKey.value = errorMessageKey(result);
  await nextTick();
  notice.value?.focus();
}

function again() {
  sent.value = false;
  email.value = '';
}
</script>

<template>
  <PublicLayout card="narrow">
    <div v-if="sent" class="stack" aria-live="polite" data-testid="forgot-sent">
      <div class="big-ic" aria-hidden="true"><Icon name="mail" size="30" /></div>
      <h1 ref="heading" tabindex="-1">{{ t('account.forgot.sentTitle') }}</h1>
      <p class="sub">{{ t('account.forgot.sent') }}</p>
      <div class="grow" />
      <button type="button" class="btn ghost" @click="again">{{ t('account.forgot.other') }}</button>
      <p class="alt"><RouterLink to="/login">{{ t('account.forgot.backToSignIn') }}</RouterLink></p>
    </div>
    <form v-else class="stack" novalidate @submit.prevent="submit">
      <div class="big-ic" aria-hidden="true">?</div>
      <h1 tabindex="-1">{{ t('account.forgot.title') }}</h1>
      <p class="sub">{{ t('account.forgot.subtitle') }}</p>
      <NoticeBox ref="notice" :visible="failureKey !== ''">
        <span>{{ failureKey ? t(failureKey) : '' }}</span>
      </NoticeBox>
      <TextField
        id="fp-email" v-model="email" :label="t('account.forgot.email')" type="email" autocomplete="email"
        inputmode="email" :error="fieldError ? t(fieldError) : ''"
      />
      <div class="grow" />
      <button class="btn" type="submit" :disabled="busy">{{ busy ? t('account.forgot.sending') : t('account.forgot.submit') }}</button>
      <p class="alt"><RouterLink to="/login">{{ t('account.forgot.backToSignIn') }}</RouterLink></p>
    </form>
  </PublicLayout>
</template>
