<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import { finishStepUp, stepUpState } from '../account/stepUp';
import { verifyTwoFactor } from '../api/twoFactor';
import ModalDialog from './ModalDialog.vue';

// ADMIN2FA1: asks for the code from the authenticator app (or a recovery code) once per session. The code lives in this dialog only.
const { t } = useI18n();
const code = ref('');
const recovery = ref(false);
const busy = ref(false);
const error = ref('');

async function verify() {
  if (!code.value.trim()) return;
  busy.value = true;
  error.value = '';
  const result = await verifyTwoFactor(code.value);
  busy.value = false;
  if (result.ok) {
    code.value = '';
    finishStepUp(true);
    return;
  }

  code.value = '';
  error.value = t(errorMessageKey(result));
}

function leave() {
  code.value = '';
  if (stepUpState.open) finishStepUp(false);
}
</script>

<template>
  <ModalDialog v-if="stepUpState.kind === 'verify'" :title="t('stepUp.title')" @close="leave">
    <form novalidate data-testid="stepup-dialog" @submit.prevent="verify">
      <p class="sub">{{ t('stepUp.intro') }}</p>
      <div class="field">
        <div class="lbl"><label for="stepup-code">{{ recovery ? t('stepUp.recoveryCode') : t('stepUp.code') }}</label></div>
        <input
          id="stepup-code" v-model="code" class="inp" :inputmode="recovery ? 'text' : 'numeric'" autocomplete="one-time-code" autocapitalize="off"
          :maxlength="recovery ? 24 : 7" data-testid="stepup-code" autofocus
        >
      </div>
      <p v-if="error" class="err" role="alert" data-testid="stepup-error">{{ error }}</p>
      <p><button type="button" class="link" data-testid="stepup-toggle" @click="recovery = !recovery; code = ''; error = ''">{{ recovery ? t('stepUp.useApp') : t('stepUp.useRecovery') }}</button></p>
      <p class="acts">
        <button type="submit" class="sbtn pri" :disabled="busy || !code.trim()" data-testid="stepup-submit">{{ t('stepUp.verify') }}</button>
        <button type="button" class="sbtn" data-testid="stepup-cancel" @click="leave">{{ t('common.cancel') }}</button>
      </p>
    </form>
  </ModalDialog>
  <ModalDialog v-else :title="t('stepUp.setupTitle')" @close="leave">
    <div data-testid="stepup-setup">
      <p>{{ t('stepUp.setupIntro') }}</p>
      <p class="acts">
        <RouterLink class="sbtn pri" to="/account/security" data-testid="stepup-profile-link" @click="leave">{{ t('stepUp.setupLink') }}</RouterLink>
        <button type="button" class="sbtn" @click="leave">{{ t('common.cancel') }}</button>
      </p>
    </div>
  </ModalDialog>
</template>

<style scoped>
.acts { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
</style>
