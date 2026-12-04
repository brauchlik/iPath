<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { describeWipe } from '../offline/freshness';
import { connection, manager } from '../services';

// Shown instead of every other screen while the copy is locked: the optional app lock (the phone's own unlock), the 30 days without a sync, or the
// server's refusal of the device. The two last ones end only when a sync confirms the device; the cases are not readable meanwhile.
const { t } = useI18n();
const working = ref(false);
const failed = ref(false);
const host = computed(() => (connection.server.value ? new URL(connection.server.value).host : ''));
const appLock = computed(() => manager.dataLock.value === 'none' && manager.appLocked.value);
const refused = computed(() => manager.dataLock.value === 'refused');

// The copy removes itself after 90 days without a sync: said here too, on the whole 30-day lock screen and in the warning window of the others.
const wipeWarning = computed(() => {
  const countdown = manager.countdown.value;
  if (!countdown || (manager.dataLock.value !== 'sync' && !countdown.warn)) return null;
  const text = describeWipe(countdown, manager.wipeMinutesOverride.value !== null);
  return t(text.key, text.params);
});

async function unlock() {
  working.value = true;
  failed.value = !(await manager.unlockApp(t('mobile.lock.appTitle')));
  working.value = false;
}

async function connect() {
  working.value = true;
  failed.value = false;
  await connection.check();
  const outcome = connection.kind.value === 'ready' ? await manager.requestSync('refresh') : null;
  failed.value = !(outcome && outcome.ok);
  working.value = false;
}

async function removeHere() {
  working.value = true;
  await connection.removeFromPhone();
  working.value = false;
}

onMounted(() => {
  if (appLock.value) void unlock();
});
</script>

<template>
  <main class="m-page m-status" data-testid="lock-screen" :data-lock="appLock ? 'app' : manager.dataLock.value">
    <template v-if="appLock">
      <h1 class="m-title">{{ t('mobile.lock.appTitle') }}</h1>
      <p class="sub">{{ t('mobile.lock.appText') }}</p>
      <button type="button" class="btn" :disabled="working" data-testid="lock-unlock" @click="unlock">{{ t('mobile.lock.unlock') }}</button>
      <p v-if="failed" class="note bad" role="alert">{{ t('mobile.lock.unlockFailed') }}</p>
    </template>
    <template v-else>
      <h1 class="m-title">{{ refused ? t('mobile.lock.refusedTitle') : t('mobile.lock.syncTitle') }}</h1>
      <p class="sub" data-testid="lock-text">{{ refused ? t('mobile.lock.refusedText', { host }) : t('mobile.lock.syncText', { host }) }}</p>
      <p v-if="wipeWarning" class="note warn" role="status" data-testid="lock-wipe-warning">{{ wipeWarning }}</p>
      <button type="button" class="btn" :disabled="working" data-testid="lock-connect" @click="connect">{{ working ? t('mobile.lock.working') : t('mobile.lock.connect') }}</button>
      <p v-if="failed" class="note bad" role="alert" data-testid="lock-failed">{{ t('mobile.lock.noConnection') }}</p>
    </template>
    <button type="button" class="btn ghost" :disabled="working" data-testid="lock-remove" @click="removeHere">{{ t('mobile.lock.remove') }}</button>
  </main>
</template>
