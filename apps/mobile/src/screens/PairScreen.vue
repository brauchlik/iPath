<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { connection, manager, platform } from '../services';
import { parsePairingUri, serverHost, typedTarget, type PairingTarget, type PairingTextError } from '../session/pairingText';
import { redeemCode, type RedeemFailure } from '../session/redeem';
import { ScanError, type QrScanHandle } from '../platform/types';

const { t } = useI18n();
// A development build (never the release one) may pair with a plain-http stub server on the computer.
const allowHttp = import.meta.env.MODE !== 'production' && import.meta.env.VITE_IPATH_ALLOW_HTTP === '1';

type Step = 'start' | 'scanning' | 'confirm' | 'working' | 'done';
const step = ref<Step>('start');
const serverText = ref('');
const codeText = ref('');
const target = ref<PairingTarget | null>(null);
const errorKey = ref('');
const video = ref<HTMLVideoElement | null>(null);
const accountName = ref<string | null>(null);
let scan: QrScanHandle | null = null;

const textErrors: Record<PairingTextError, string> = {
  format: 'mobile.pair.badText',
  insecure: 'mobile.pair.insecure',
  code: 'mobile.pair.badCode',
};
const failures: Record<RedeemFailure, string> = {
  invalid: 'mobile.pair.failInvalid',
  limit: 'mobile.pair.failLimit',
  rateLimited: 'mobile.pair.failRate',
  unreachable: 'mobile.pair.failUnreachable',
  unavailable: 'mobile.pair.failUnavailable',
  invalidAnswer: 'mobile.pair.failUnavailable',
};
const host = computed(() => (target.value ? serverHost(target.value.server) : ''));

function stopScan() {
  scan?.stop();
  scan = null;
}

onBeforeUnmount(stopScan);

async function startScan() {
  errorKey.value = '';
  step.value = 'scanning';
  await nextTick();
  const element = video.value;
  if (!element) return;
  try {
    scan = await platform.qrScanner.start(element, (text) => {
      stopScan();
      const parsed = parsePairingUri(text, { allowHttp });
      if (parsed.ok) {
        target.value = parsed.value;
        step.value = 'confirm';
      } else {
        errorKey.value = textErrors[parsed.error];
        step.value = 'start';
      }
    });
  } catch (error) {
    errorKey.value = error instanceof ScanError && error.reason === 'denied' ? 'mobile.pair.cameraDenied' : 'mobile.pair.cameraUnavailable';
    step.value = 'start';
  }
}

function cancelScan() {
  stopScan();
  step.value = 'start';
}

function useTyped() {
  errorKey.value = '';
  const parsed = typedTarget(serverText.value, codeText.value, { allowHttp });
  if (!parsed.ok) {
    errorKey.value = textErrors[parsed.error];
    return;
  }

  target.value = parsed.value;
  step.value = 'confirm';
}

async function pair() {
  const chosen = target.value;
  if (!chosen) return;
  errorKey.value = '';
  step.value = 'working';
  const result = await redeemCode(chosen.server, chosen.code, platform.deviceName);
  if (!result.ok) {
    errorKey.value = failures[result.failure];
    step.value = 'start';
    return;
  }

  accountName.value = result.paired.displayName;
  await connection.adopt(chosen.server, result.paired);
  step.value = 'done';
}

function open() {
  connection.finishPairing();
}
</script>

<template>
  <main class="m-page" data-testid="pair-screen">
    <h1 class="m-title">{{ t('mobile.pair.title') }}</h1>
    <div v-if="manager.wipeNotice.value && step === 'start'" class="note warn" role="status" data-testid="self-wipe-notice">
      {{ t('mobile.wipe.selfDone') }}
      <template v-if="manager.wipeNotice.value.outbox"> {{ t('mobile.wipe.selfDoneOutbox') }}</template>
    </div>

    <template v-if="step === 'start'">
      <p class="sub" data-testid="pair-guide">{{ t('mobile.pair.guide') }}</p>
      <div v-if="errorKey" class="note bad" role="alert" data-testid="pair-error">{{ t(errorKey) }}</div>
      <button type="button" class="btn" data-testid="pair-scan" @click="startScan">{{ t('mobile.pair.scan') }}</button>
      <h2 class="m-h2">{{ t('mobile.pair.typeTitle') }}</h2>
      <form class="m-form" novalidate @submit.prevent="useTyped">
        <label for="pair-server">{{ t('mobile.pair.server') }}</label>
        <input id="pair-server" v-model="serverText" class="inp" type="url" inputmode="url" autocapitalize="none" autocomplete="off" spellcheck="false" data-testid="pair-server">
        <label for="pair-code">{{ t('mobile.pair.code') }}</label>
        <input id="pair-code" v-model="codeText" class="inp" type="text" autocapitalize="characters" autocomplete="off" spellcheck="false" data-testid="pair-code">
        <button type="submit" class="btn ghost" data-testid="pair-typed">{{ t('mobile.pair.continue') }}</button>
      </form>
    </template>

    <template v-else-if="step === 'scanning'">
      <p class="sub">{{ t('mobile.pair.scanning') }}</p>
      <video ref="video" class="m-video" muted playsinline data-testid="pair-video" />
      <button type="button" class="btn ghost" @click="cancelScan">{{ t('mobile.pair.cancel') }}</button>
    </template>

    <template v-else-if="step === 'confirm'">
      <h2 class="m-h2">{{ t('mobile.pair.confirmTitle') }}</h2>
      <p class="sub" data-testid="pair-confirm-text">{{ t('mobile.pair.confirmText', { host }) }}</p>
      <p class="m-server" data-testid="pair-confirm-server">{{ target?.server }}</p>
      <button type="button" class="btn" data-testid="pair-confirm" @click="pair">{{ t('mobile.pair.confirm') }}</button>
      <button type="button" class="btn ghost" @click="step = 'start'">{{ t('mobile.pair.cancel') }}</button>
    </template>

    <p v-else-if="step === 'working'" class="sub" aria-busy="true">{{ t('mobile.pair.working') }}</p>

    <template v-else>
      <div class="note ok" role="status" data-testid="pair-done">
        <span v-if="accountName">{{ t('mobile.pair.doneText', { server: host, name: accountName }) }}</span>
        <span v-else>{{ t('mobile.pair.doneNoName', { server: host }) }}</span>
      </div>
      <button type="button" class="btn" data-testid="pair-open" @click="open">{{ t('mobile.pair.open') }}</button>
    </template>
  </main>
</template>
