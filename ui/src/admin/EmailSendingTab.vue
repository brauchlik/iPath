<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { getMailSendingStatus, pauseMailSending, resumeMailSending, sendMailNow, type MailSendingStatus } from '../api/mail';
import EmailLogGrid from './EmailLogGrid.vue';
import EmailSuspendedList from './EmailSuspendedList.vue';
import EmailTestCard from './EmailTestCard.vue';
import Icon from '../components/Icon.vue';

// Mockup 19, Sending tab: the paused band, the Outgoing mail card (On / Paused, send the queue now), and below it Log, Suspended alerts and
// Test. The server holds the pause: it is the sender's own gate, not this page's.
// Pausing and resuming move the settings version: the page re-reads the settings, so the Settings tab does not save with a stale one.
const emit = defineEmits<{ switched: [] }>();
const { t, locale } = useI18n();
const status = ref<MailSendingStatus | null>(null);
const part = ref<'log' | 'suspended' | 'test'>('log');
const message = ref('');
const bad = ref(false);
const busy = ref(false);
const log = ref<InstanceType<typeof EmailLogGrid> | null>(null);

const when = (iso: string | null) => (iso ? formatDateTime(iso, locale.value as Locale) : '');
const sourceText = computed(() => (status.value?.source === 'Settings' ? t('admin.email.sending.fromSettings') : status.value?.source === 'Configuration' ? t('admin.email.sending.fromConfiguration') : t('admin.email.sending.fromNowhere')));

async function load() {
  const result = await getMailSendingStatus();
  if (result.ok) status.value = result.data;
}

async function act(run: () => Promise<{ ok: boolean }>, done: string) {
  busy.value = true;
  message.value = '';
  const result = await run();
  busy.value = false;
  bad.value = !result.ok;
  message.value = result.ok ? done : t('common.error.generic');
  await load();
  await log.value?.reload();
  emit('switched');
}

const setPaused = (paused: boolean) => {
  if (status.value?.paused === paused) return Promise.resolve();
  return act(paused ? pauseMailSending : resumeMailSending, paused ? t('admin.email.sending.nowPaused') : t('admin.email.sending.nowOn'));
};

const sendNow = async () => {
  busy.value = true;
  message.value = '';
  const result = await sendMailNow();
  busy.value = false;
  bad.value = !result.ok;
  message.value = result.ok ? t('admin.email.sending.sentNow', { n: result.data.queued }) : result.code === 'Mail.Paused' ? t('admin.email.sending.pausedNoSend') : t('common.error.generic');
  await load();
  await log.value?.reload();
};

onMounted(load);
</script>

<template>
  <div class="send" data-testid="mail-sending">
    <div v-if="status?.paused" class="pausedband" role="status" data-testid="mail-paused-band">
      <b>⏸ {{ t('admin.email.sending.pausedTitle') }}</b>
      {{ t('admin.email.sending.pausedSince', { when: when(status.pausedOn), by: status.pausedBy ?? t('admin.email.sending.someone') }) }}
      {{ t('admin.email.sending.pausedHint') }}
    </div>

    <section v-if="status" class="gcard mbox" data-testid="mail-card">
      <div class="top">
        <div>
          <b>{{ t('admin.email.sending.card') }}</b>
          <small data-testid="mail-source">{{ sourceText }}</small>
        </div>
        <div class="seg" role="group" :aria-label="t('admin.email.sending.card')">
          <button type="button" :class="{ on: !status.paused }" :aria-pressed="!status.paused" :disabled="busy" data-testid="mail-on" @click="setPaused(false)">{{ t('admin.email.sending.on') }}</button>
          <button type="button" :class="{ on: status.paused }" :aria-pressed="status.paused" :disabled="busy" data-testid="mail-pause" @click="setPaused(true)">{{ t('admin.email.sending.paused') }}</button>
        </div>
      </div>
      <div class="meta">
        <span data-testid="mail-meta">
          {{ status.lastSentOn ? t('admin.email.sending.lastSent', { when: when(status.lastSentOn) }) : t('admin.email.sending.neverSent') }}
          · {{ t('admin.email.sending.queued', { n: status.queued }) }} · {{ t('admin.email.sending.failedToday', { n: status.failedToday }) }}
        </span>
        <button type="button" class="abtn sm" :disabled="busy || status.paused || status.source === 'None'" data-testid="mail-send-now" @click="sendNow"><Icon name="send" size="16" /> {{ t('admin.email.sending.sendNow') }}</button>
      </div>
      <p v-if="message" class="msg" :class="{ bad }" role="status" data-testid="mail-message">{{ message }}</p>
    </section>

    <div class="gchips parts" role="group" :aria-label="t('admin.email.sending.card')">
      <button type="button" class="gchip" :class="{ on: part === 'log' }" :aria-pressed="part === 'log'" data-testid="mail-part-log" @click="part = 'log'">{{ t('admin.email.part.log') }}</button>
      <button type="button" class="gchip" :class="{ on: part === 'suspended' }" :aria-pressed="part === 'suspended'" data-testid="mail-part-suspended" @click="part = 'suspended'">
        {{ t('admin.email.part.suspended') }}<b v-if="status">{{ status.suspendedAlerts }}</b>
      </button>
      <button type="button" class="gchip" :class="{ on: part === 'test' }" :aria-pressed="part === 'test'" data-testid="mail-part-test" @click="part = 'test'">{{ t('admin.email.part.test') }}</button>
    </div>
    <EmailLogGrid v-show="part === 'log'" ref="log" />
    <EmailSuspendedList v-if="part === 'suspended'" @changed="load" />
    <EmailTestCard v-if="part === 'test'" />
  </div>
</template>

<style scoped>
.send { display: grid; gap: 14px; }
.pausedband { border: 1px solid color-mix(in srgb, var(--warn) 35%, var(--line)); background: var(--warn-soft); color: var(--text); border-radius: 8px; padding: 10px 14px; font-size: 13px; line-height: 1.5; }
.mbox .top { display: flex; align-items: center; justify-content: space-between; gap: 16px; padding: 14px 18px; border-bottom: 1px solid var(--line); }
.mbox .top small { display: block; color: var(--text-3); font-size: 12.5px; margin-top: 2px; }
.seg { display: inline-flex; border: 1px solid var(--line); border-radius: 6px; overflow: hidden; }
.seg button { border: 0; background: var(--surface); color: var(--text-2); padding: 5px 14px; font: inherit; font-size: 13px; cursor: pointer; }
.seg button.on { background: var(--accent); color: #fff; }
.seg button:disabled { cursor: default; }
.meta { display: flex; align-items: center; justify-content: space-between; gap: 16px; padding: 10px 18px; color: var(--text-2); font-size: 13px; }
.msg { margin: 0; padding: 0 18px 12px; color: var(--text-3); font-size: 12.5px; }
.msg.bad { color: var(--bad); }
.parts { margin: 0; }
</style>
