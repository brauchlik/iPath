<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import {
  confirmTwoFactor, disableTwoFactor, getTwoFactor, newRecoveryCodes, startTwoFactorSetup, verifyTwoFactor,
  type TwoFactorSetup, type TwoFactorStatus,
} from '../api/twoFactor';
import { formatDateTime } from '../i18n/formatDate';
import { useSession } from '../session/useSession';
import type { Locale } from '../i18n/locale';
import CopyButton from './CopyButton.vue';
import PairingQr from './PairingQr.vue';
import PasswordField from './PasswordField.vue';

// ADMIN2FA1: "Two-factor authentication" on the profile of a system admin: status, set up (password, then the QR code and the secret as text, then the first
// code), switch off, new recovery codes and "enter a code now". The secret and the recovery codes live in this component only, are shown once and dropped
// when they are dismissed. The server decides every call.
const { t, locale } = useI18n();
const me = useSession().me;
const hasPassword = computed(() => me.value?.account.hasPassword ?? true);
type Mode = 'idle' | 'password' | 'scan' | 'codes' | 'off' | 'renew' | 'verify';
const status = ref<'loading' | 'ready' | 'error'>('loading');
const info = ref<TwoFactorStatus | null>(null);
const mode = ref<Mode>('idle');
const password = ref('');
const code = ref('');
const setup = ref<TwoFactorSetup | null>(null);
const codes = ref<string[]>([]);
const busy = ref(false);
const error = ref('');
const done = ref('');
const reauthHint = computed(() => !hasPassword.value
  ? (info.value?.enabled ? t('twoFactor.reauthAgainNoPassword') : t('twoFactor.reauthNoPassword'))
  : (info.value?.enabled ? t('twoFactor.reauthAgain') : t('twoFactor.reauth')));

async function load() {
  const result = await getTwoFactor();
  if (!result.ok) {
    status.value = 'error';
    return;
  }

  info.value = result.data;
  status.value = 'ready';
}

function open(next: Mode) {
  mode.value = next;
  password.value = '';
  code.value = '';
  error.value = '';
  done.value = '';
}

function fail(result: { status: number; code: string | null }) {
  error.value = t(errorMessageKey(result));
  code.value = '';
}

async function start() {
  busy.value = true;
  const result = await startTwoFactorSetup(hasPassword.value ? password.value : null, info.value?.enabled ? code.value : undefined);
  busy.value = false;
  password.value = '';
  if (!result.ok) return fail(result);
  setup.value = result.data;
  open('scan');
}

async function confirm() {
  busy.value = true;
  const result = await confirmTwoFactor(code.value);
  busy.value = false;
  if (!result.ok) return fail(result);
  setup.value = null;
  codes.value = result.data.recoveryCodes;
  await load();
  open('codes');
}

async function renew() {
  busy.value = true;
  const result = await newRecoveryCodes(code.value);
  busy.value = false;
  if (!result.ok) return fail(result);
  codes.value = result.data.recoveryCodes;
  await load();
  open('codes');
}

async function off() {
  busy.value = true;
  const result = await disableTwoFactor(hasPassword.value ? password.value : null, code.value);
  busy.value = false;
  password.value = '';
  if (!result.ok) return fail(result);
  await load();
  open('idle');
  done.value = t('twoFactor.switchedOff');
}

async function verifyNow() {
  busy.value = true;
  const result = await verifyTwoFactor(code.value);
  busy.value = false;
  if (!result.ok) return fail(result);
  await load();
  open('idle');
  done.value = t('twoFactor.verifiedNow');
}

function dismissCodes() {
  codes.value = [];
  open('idle');
}

onMounted(load);
</script>

<template>
  <section class="grp tfa" data-testid="two-factor">
    <h2>{{ t('twoFactor.title') }}</h2>
    <div class="body">
      <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <p v-else-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
      <template v-else-if="info">
        <template v-if="mode === 'idle'">
          <p class="sub" data-testid="tfa-status">
            {{ info.enabled ? t('twoFactor.on', { date: formatDateTime(info.enabledOn ?? '', locale as Locale), count: info.recoveryCodesLeft }) : t('twoFactor.off') }}
          </p>
          <p v-if="info.enabled" class="sub" data-testid="tfa-session">{{ info.verified ? t('twoFactor.sessionVerified') : t('twoFactor.sessionNotVerified') }}</p>
          <p class="hint">{{ t('twoFactor.hint') }}</p>
          <p v-if="done" class="sub" role="status" data-testid="tfa-done">{{ done }}</p>
          <p class="actions">
            <button v-if="!info.enabled" type="button" class="sbtn pri" data-testid="tfa-setup" @click="open('password')">{{ t('twoFactor.setUp') }}</button>
            <template v-else>
              <button v-if="!info.verified" type="button" class="sbtn pri" data-testid="tfa-verify" @click="open('verify')">{{ t('twoFactor.enterCode') }}</button>
              <button type="button" class="sbtn" data-testid="tfa-renew" @click="open('renew')">{{ t('twoFactor.newCodes') }}</button>
              <button type="button" class="sbtn" data-testid="tfa-resetup" @click="open('password')">{{ t('twoFactor.setUpAgain') }}</button>
              <button type="button" class="sbtn dng" data-testid="tfa-off" @click="open('off')">{{ t('twoFactor.switchOff') }}</button>
            </template>
          </p>
        </template>

        <form v-else-if="mode === 'password'" novalidate @submit.prevent="start">
          <p class="sub">{{ reauthHint }}</p>
          <PasswordField v-if="hasPassword" id="tfa-password" v-model="password" :label="t('twoFactor.password')" autocomplete="current-password" />
          <div v-if="info.enabled" class="field">
            <div class="lbl"><label for="tfa-code">{{ t('twoFactor.code') }}</label></div>
            <input id="tfa-code" v-model="code" class="inp" inputmode="text" autocomplete="one-time-code" maxlength="24" data-testid="tfa-code">
          </div>
          <p v-if="error" class="err" role="alert" data-testid="tfa-error">{{ error }}</p>
          <p class="actions">
            <button type="submit" class="sbtn pri" :disabled="busy || (hasPassword && !password)" data-testid="tfa-continue">{{ t('twoFactor.continue') }}</button>
            <button type="button" class="sbtn" @click="open('idle')">{{ t('common.cancel') }}</button>
          </p>
        </form>

        <form v-else-if="mode === 'scan' && setup" novalidate @submit.prevent="confirm">
          <p class="sub">{{ t('twoFactor.scan') }}</p>
          <PairingQr :text="setup.uri" :label="t('twoFactor.qrLabel')" />
          <p class="sub">{{ t('twoFactor.manual') }}</p>
          <p class="keyrow"><code class="secret" data-testid="tfa-secret">{{ setup.secret }}</code><CopyButton :text="setup.secret" :name="t('twoFactor.copyKey')" data-testid="tfa-secret-copy" /></p>
          <div class="field">
            <div class="lbl"><label for="tfa-first">{{ t('twoFactor.firstCode') }}</label></div>
            <input id="tfa-first" v-model="code" class="inp" inputmode="numeric" autocomplete="one-time-code" maxlength="7" data-testid="tfa-first-code">
          </div>
          <p v-if="error" class="err" role="alert" data-testid="tfa-error">{{ error }}</p>
          <p class="actions">
            <button type="submit" class="sbtn pri" :disabled="busy || !code.trim()" data-testid="tfa-confirm">{{ t('twoFactor.switchOn') }}</button>
            <button type="button" class="sbtn" @click="setup = null; open('idle')">{{ t('common.cancel') }}</button>
          </p>
        </form>

        <div v-else-if="mode === 'codes'" data-testid="tfa-codes">
          <p class="note warn">{{ t('twoFactor.codesOnce') }}</p>
          <ul class="rc"><li v-for="c in codes" :key="c"><code>{{ c }}</code></li></ul>
          <p class="actions">
            <CopyButton :text="codes.join('\n')" :label="t('common.copyAll')" :name="t('twoFactor.copyCodes')" data-testid="tfa-codes-copy" />
            <button type="button" class="sbtn pri" data-testid="tfa-codes-done" @click="dismissCodes">{{ t('twoFactor.codesStored') }}</button>
          </p>
        </div>

        <form v-else-if="mode === 'renew' || mode === 'verify'" novalidate @submit.prevent="mode === 'renew' ? renew() : verifyNow()">
          <p class="sub">{{ mode === 'renew' ? t('twoFactor.renewHint') : t('twoFactor.verifyHint') }}</p>
          <div class="field">
            <div class="lbl"><label for="tfa-any">{{ t('twoFactor.code') }}</label></div>
            <input id="tfa-any" v-model="code" class="inp" inputmode="text" autocomplete="one-time-code" maxlength="24" data-testid="tfa-code">
          </div>
          <p v-if="error" class="err" role="alert" data-testid="tfa-error">{{ error }}</p>
          <p class="actions">
            <button type="submit" class="sbtn pri" :disabled="busy || !code.trim()" data-testid="tfa-continue">{{ mode === 'renew' ? t('twoFactor.newCodes') : t('stepUp.verify') }}</button>
            <button type="button" class="sbtn" @click="open('idle')">{{ t('common.cancel') }}</button>
          </p>
        </form>

        <form v-else-if="mode === 'off'" novalidate @submit.prevent="off">
          <p class="sub">{{ hasPassword ? t('twoFactor.offHint') : t('twoFactor.offHintNoPassword') }}</p>
          <PasswordField v-if="hasPassword" id="tfa-off-password" v-model="password" :label="t('twoFactor.password')" autocomplete="current-password" />
          <div class="field">
            <div class="lbl"><label for="tfa-off-code">{{ t('twoFactor.code') }}</label></div>
            <input id="tfa-off-code" v-model="code" class="inp" inputmode="text" autocomplete="one-time-code" maxlength="24" data-testid="tfa-code">
          </div>
          <p v-if="error" class="err" role="alert" data-testid="tfa-error">{{ error }}</p>
          <p class="actions">
            <button type="submit" class="sbtn dng" :disabled="busy || (hasPassword && !password) || !code.trim()" data-testid="tfa-off-submit">{{ t('twoFactor.switchOff') }}</button>
            <button type="button" class="sbtn" @click="open('idle')">{{ t('common.cancel') }}</button>
          </p>
        </form>
      </template>
    </div>
  </section>
</template>

<style scoped>
.body { padding: 10px 14px 14px; }
.hint { font-size: 12.5px; color: var(--text-3); margin: 6px 0; }
.actions { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.keyrow { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.secret { display: inline-block; max-width: 100%; overflow-wrap: anywhere; word-break: break-all; font-size: 14px; letter-spacing: 1px; }
.rc { list-style: none; margin: 0 0 10px; padding: 0; display: grid; grid-template-columns: repeat(auto-fill, minmax(190px, 1fr)); gap: 6px; }
.rc code { font-size: 14px; }
</style>
