<script setup lang="ts">
import { nextTick, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { resendConfirmation } from '../api/account';
import { errorMessageKey } from '../account/errorMessages';
import PublicLayout from '../components/PublicLayout.vue';
import NoticeBox from '../components/NoticeBox.vue';
import TextField from '../components/TextField.vue';
import Icon from '../components/Icon.vue';

const { t } = useI18n();

// The address comes in the history entry's state, never in the URL; after a reload it is still there.
const stateEmail = typeof window.history.state?.email === 'string' ? (window.history.state.email as string) : '';
const email = ref(stateEmail);
const busy = ref(false);
const sent = ref(false);
const fieldError = ref('');
const failureKey = ref('');
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);

async function resend() {
  sent.value = false;
  failureKey.value = '';
  fieldError.value = email.value.trim() ? '' : 'common.field.required';
  if (fieldError.value) {
    await nextTick();
    document.getElementById('cm-email')?.focus();
    return;
  }

  busy.value = true;
  const result = await resendConfirmation(email.value.trim());
  busy.value = false;
  if (result.ok) {
    sent.value = true;
  } else {
    failureKey.value = errorMessageKey(result);
  }

  await nextTick();
  notice.value?.focus();
}
</script>

<template>
  <PublicLayout card="narrow">
    <form class="stack" novalidate @submit.prevent="resend">
      <div class="big-ic" aria-hidden="true"><Icon name="mail" size="30" /></div>
      <h1 tabindex="-1">{{ t('account.checkMail.title') }}</h1>
      <p v-if="stateEmail" class="sub">
        <i18n-t keypath="account.checkMail.sentTo" scope="global">
          <template #email><span class="mail">{{ stateEmail }}</span></template>
        </i18n-t>
      </p>
      <p v-else class="sub">{{ t('account.checkMail.sentGeneric') }}</p>
      <div class="note"><Icon name="info" size="20" /><span>{{ t('account.checkMail.known') }}</span></div>
      <NoticeBox ref="notice" :visible="sent || failureKey !== ''" :tone="sent ? 'ok' : 'bad'">
        <span>{{ sent ? t('account.checkMail.resent') : t(failureKey || 'common.error.generic') }}</span>
      </NoticeBox>
      <TextField
        v-if="!stateEmail" id="cm-email" v-model="email" :label="t('account.checkMail.email')" type="email"
        autocomplete="email" inputmode="email" :error="fieldError ? t(fieldError) : ''"
      />
      <div class="grow" />
      <button class="btn ghost" type="submit" :disabled="busy">{{ t('account.checkMail.resend') }}</button>
      <p class="alt"><RouterLink to="/login">{{ t('account.checkMail.backToSignIn') }}</RouterLink></p>
    </form>
  </PublicLayout>
</template>
