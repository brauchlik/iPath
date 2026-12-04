<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { ageKeys, describeAge, describeWipe } from '../offline/freshness';
import { manager } from '../services';

// On every screen: whether the phone is offline and how old the copy is ("Updated 3 h ago"). Tapping it asks for a sync.
const { t } = useI18n();
const now = ref(new Date());
let timer: ReturnType<typeof setInterval> | undefined;
onMounted(() => {
  timer = setInterval(() => (now.value = new Date()), 30_000);
});
onBeforeUnmount(() => clearInterval(timer));

const offline = computed(() => !manager.online.value);
const age = computed(() => {
  const value = describeAge(now.value, manager.lastSyncOn.value);
  if (!value) return t('mobile.offline.neverSynced');
  return t(ageKeys[value.unit], { count: value.value });
});
const wipeWarning = computed(() => {
  const countdown = manager.countdown.value;
  if (manager.phase.value !== 'open' || !countdown?.warn) return null;
  const text = describeWipe(countdown, manager.wipeMinutesOverride.value !== null);
  return t(text.key, text.params);
});
const shown = computed(() => manager.phase.value === 'open' || offline.value);
</script>

<template>
  <div v-if="shown" class="m-fresh" :class="{ off: offline }" role="status" data-testid="freshness">
    <b v-if="offline" data-testid="offline-indicator">{{ t('mobile.offline.indicator') }}</b>
    <span v-if="manager.phase.value === 'open'" data-testid="updated-text">{{ manager.syncing.value ? t('mobile.offline.syncing') : age }}</span>
    <button v-if="manager.phase.value === 'open' && !manager.syncing.value" type="button" class="linkbtn" data-testid="refresh" @click="manager.requestSync('refresh')">{{ t('mobile.offline.refresh') }}</button>
    <span v-if="wipeWarning" class="bad" data-testid="wipe-warning">{{ wipeWarning }}</span>
  </div>
</template>
