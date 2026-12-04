<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { PairingCode } from '../api/devices';
import PairingQr from './PairingQr.vue';

// A pairing code in plain view (MOB1 pattern, in the design catalog): the QR for the phone, the server address, the code in groups of four
// and the time left. Nothing here is stored or put into an address; the parent drops the code when it expires or the page is left.
const props = defineProps<{ pairing: PairingCode; secondsLeft: number }>();
const emit = defineEmits<{ again: []; close: [] }>();
const { t } = useI18n();

const grouped = computed(() => `${props.pairing.code.slice(0, 4)} ${props.pairing.code.slice(4)}`);
const clock = computed(() => {
  const seconds = Math.max(0, props.secondsLeft);
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
});
const expired = computed(() => props.secondsLeft <= 0);
</script>

<template>
  <div class="pcard" data-testid="pairing-card">
    <PairingQr v-if="!expired" :text="pairing.pairingUri" :label="t('devices.qrLabel')" />
    <div class="pbody">
      <dl>
        <dt>{{ t('devices.server') }}</dt>
        <dd data-testid="pairing-server">{{ pairing.server }}</dd>
        <dt>{{ t('devices.code') }}</dt>
        <dd class="pcode" data-testid="pairing-code">{{ expired ? '···· ····' : grouped }}</dd>
      </dl>
      <p v-if="!expired" class="ptime" data-testid="pairing-countdown" role="timer">{{ t('devices.expiresIn', { time: clock }) }}</p>
      <p v-else class="ptime bad" data-testid="pairing-expired" role="status">{{ t('devices.expired') }}</p>
      <p class="sub">{{ t('devices.scanHelp') }}</p>
      <div class="pactions">
        <button type="button" class="sbtn" data-testid="pairing-again" @click="emit('again')">{{ t('devices.newCode') }}</button>
        <button type="button" class="sbtn" data-testid="pairing-close" @click="emit('close')">{{ t('devices.hideCode') }}</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.pcard { display: flex; gap: 24px; align-items: flex-start; flex-wrap: wrap; background: var(--surface); border: 1px solid var(--line); border-radius: var(--radius); padding: 18px; }
.pbody { min-width: 240px; flex: 1; }
dl { margin: 0 0 8px; }
dt { font-size: 12px; color: var(--text-3); margin-top: 8px; }
dd { margin: 2px 0 0; font-size: 14px; overflow-wrap: anywhere; }
.pcode { font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; font-size: 30px; letter-spacing: .12em; font-weight: 600; }
.ptime { margin: 4px 0 8px; font-variant-numeric: tabular-nums; color: var(--text-2); }
.ptime.bad { color: var(--bad); font-weight: 600; }
.pactions { display: flex; gap: 8px; }
</style>
