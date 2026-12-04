<script setup lang="ts">
import { computed, defineAsyncComponent, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { localeNames, supportedLocales, type Locale } from '@ui/i18n/locale';
import { setLocale } from '../i18n';
import { connection, manager, noticeSettings, notices, platform } from '../services';
import PendingComments from '../components/PendingComments.vue';
import { ageKeys, describeAge } from '../offline/freshness';

// The pairing at a glance (server, account, version), the language, and Unpair: the device removes itself (never another one) and the app
// deletes what it stored. If the server cannot be reached the person may remove it from this phone only.
const { t, locale } = useI18n();
// The version and the build's commit (a short hash, in every build: it tells two builds of one version apart, and says nothing private).
const version = `${__APP_VERSION__} · ${__APP_COMMIT__}`;
const host = computed(() => (connection.server.value ? new URL(connection.server.value).host : ''));
const account = computed(() => connection.pairing.value?.accountName ?? '');
type Step = 'idle' | 'confirm' | 'working' | 'unreachable' | 'failed';
const step = ref<Step>('idle');

async function unpair() {
  step.value = 'working';
  const outcome = await connection.unpair();
  if (outcome !== 'done') step.value = outcome;
}

async function localOnly() {
  await connection.forgetLocally();
}

const appLockMessage = ref('');
const appLockSupported = ref(true);
void platform.deviceUnlock.available().then((value) => (appLockSupported.value = value));

async function toggleAppLock(event: Event) {
  const wanted = (event.target as HTMLInputElement).checked;
  appLockMessage.value = '';
  const done = await manager.setAppLock(wanted);
  if (!done) {
    (event.target as HTMLInputElement).checked = manager.appLockEnabled.value;
    appLockMessage.value = appLockSupported.value ? t('mobile.settings.appLockFailed') : t('mobile.settings.appLockNone');
  }
}

// "Notifications on this phone" (MOB8): the switch is a preference of this phone; it only counts while the phone's permission is granted. Switching it on asks for the
// permission if it was never asked; a "no" (or a block in the phone's settings) is explained here and nowhere else.
const noticePermission = ref(notices.currentPermission());
void notices.refreshPermission().then((value) => (noticePermission.value = value));

async function toggleNotices(event: Event) {
  const wanted = (event.target as HTMLInputElement).checked;
  noticeSettings.setEnabled(wanted);
  // Switched off: what is already in the shade goes too.
  if (!wanted) void platform.notifier.clear();
  if (wanted) noticePermission.value = await notices.enableFromSettings();
}

const noticeNote = computed(() => {
  if (!noticeSettings.enabled.value) return '';
  if (noticePermission.value === 'denied') return t('mobile.settings.localNoticesBlocked');
  if (noticePermission.value === 'unsupported') return t('mobile.settings.localNoticesUnsupported');
  return '';
});

const lastUpdate = computed(() => {
  const age = describeAge(new Date(), manager.lastSyncOn.value);
  if (!age) return t('mobile.offline.neverSynced');
  return t(ageKeys[age.unit], { count: age.value });
});

// Test builds only: the fields that shorten the 30-day lock and the 90-day self-wipe. The import sits in a branch that is false in the production build, so the chunk is not built.
const DebugSettings = __DEBUG_TOOLS__ ? defineAsyncComponent(() => import('../components/DebugSettings.vue')) : null;

const choose = (event: Event) => void setLocale((event.target as HTMLSelectElement).value as Locale);
</script>

<template>
  <main class="m-page" data-testid="settings-screen">
    <h1 class="m-title">{{ t('mobile.settings.title') }}</h1>
    <dl class="m-facts">
      <dt>{{ t('mobile.settings.server') }}</dt><dd data-testid="settings-server">{{ host }}</dd>
      <dt v-if="account">{{ t('mobile.settings.account') }}</dt><dd v-if="account" data-testid="settings-account">{{ account }}</dd>
      <dt>{{ t('mobile.settings.version') }}</dt><dd data-testid="settings-version">{{ version }}</dd>
    </dl>
    <label class="m-label" for="settings-language">{{ t('mobile.settings.language') }}</label>
    <select id="settings-language" class="inp" :value="locale" @change="choose">
      <option v-for="code in supportedLocales" :key="code" :value="code">{{ localeNames[code] }}</option>
    </select>

    <h2 class="m-h2">{{ t('mobile.settings.offlineTitle') }}</h2>
    <p v-if="manager.phase.value === 'unavailable'" class="note warn" role="status" data-testid="copy-unavailable">{{ t('mobile.settings.copyUnavailable') }}</p>
    <dl v-else class="m-facts">
      <dt>{{ t('mobile.settings.lastSync') }}</dt><dd data-testid="settings-last-sync">{{ lastUpdate }}</dd>
      <dt>{{ t('mobile.settings.outbox') }}</dt><dd data-testid="settings-outbox">{{ manager.outboxCount.value }}</dd>
    </dl>
    <PendingComments :items="manager.outboxItems.value" @discard="manager.discardOutbox" />
    <h3 class="m-h3">{{ t('mobile.settings.appLock') }}</h3>
    <label class="m-check"><input type="checkbox" :checked="manager.appLockEnabled.value" data-testid="app-lock" @change="toggleAppLock"> {{ t('mobile.settings.appLockOn') }}</label>
    <p class="sub">{{ t('mobile.settings.appLockText') }}</p>
    <p v-if="appLockMessage" class="note warn" role="alert">{{ appLockMessage }}</p>
    <component :is="DebugSettings" v-if="DebugSettings" />

    <h2 class="m-h2">{{ t('mobile.settings.localNoticesTitle') }}</h2>
    <label class="m-check"><input type="checkbox" :checked="noticeSettings.enabled.value" data-testid="local-notices" @change="toggleNotices"> {{ t('mobile.settings.localNotices') }}</label>
    <p class="sub">{{ t('mobile.settings.localNoticesText') }}</p>
    <p v-if="noticeNote" class="note warn" role="status" data-testid="local-notices-note">{{ noticeNote }}</p>

    <h2 class="m-h2">{{ t('mobile.notices.title') }}</h2>
    <p class="sub">{{ t('mobile.settings.noticesText') }}</p>
    <RouterLink class="btn ghost" to="/notices" data-testid="open-notices">{{ t('mobile.notices.title') }}</RouterLink>

    <h2 class="m-h2">{{ t('mobile.settings.unpairTitle') }}</h2>
    <template v-if="step === 'idle'">
      <p class="sub">{{ t('mobile.settings.unpairText') }}</p>
      <button type="button" class="btn ghost" data-testid="unpair" @click="step = 'confirm'">{{ t('mobile.settings.unpair') }}</button>
    </template>
    <template v-else-if="step === 'confirm'">
      <p class="note warn" role="alert" data-testid="unpair-confirm-text">{{ t('mobile.settings.unpairConfirmText') }}</p>
      <button type="button" class="btn" data-testid="unpair-confirm" @click="unpair">{{ t('mobile.settings.unpairConfirm') }}</button>
      <button type="button" class="btn ghost" @click="step = 'idle'">{{ t('mobile.pair.cancel') }}</button>
    </template>
    <p v-else-if="step === 'working'" class="sub" aria-busy="true">{{ t('mobile.settings.unpairing') }}</p>
    <template v-else-if="step === 'unreachable'">
      <p class="note warn" role="alert" data-testid="unpair-unreachable">{{ t('mobile.settings.unpairUnreachable') }}</p>
      <button type="button" class="btn" data-testid="unpair-local" @click="localOnly">{{ t('mobile.settings.unpairLocal') }}</button>
      <button type="button" class="btn ghost" @click="step = 'idle'">{{ t('mobile.pair.cancel') }}</button>
    </template>
    <template v-else>
      <p class="note bad" role="alert" data-testid="unpair-failed">{{ t('mobile.settings.unpairFailed') }}</p>
      <button type="button" class="btn ghost" @click="step = 'idle'">{{ t('shell.retry') }}</button>
      <button type="button" class="btn" data-testid="unpair-local-failed" @click="localOnly">{{ t('mobile.settings.unpairLocal') }}</button>
    </template>
  </main>
</template>
