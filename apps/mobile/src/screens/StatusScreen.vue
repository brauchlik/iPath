<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute } from 'vue-router';
import { connection } from '../services';

// One screen for the states in which the app cannot show cases: the device was removed (also after a password reset, which removes the
// account's devices), it expired (unused too long), the server needs a newer app, the terms must be accepted on the web, or the server cannot be reached.
const { t } = useI18n();
const route = useRoute();

type Kind = 'removed' | 'expired' | 'refused' | 'tooOld' | 'terms' | 'unreachable';
const kinds: readonly Kind[] = ['removed', 'expired', 'refused', 'tooOld', 'terms', 'unreachable'];
const kind = computed<Kind>(() => (kinds as readonly string[]).includes(String(route.params.kind)) ? (route.params.kind as Kind) : 'unreachable');
const pairAgain = computed(() => kind.value === 'removed' || kind.value === 'expired');
const busy = computed(() => connection.kind.value === 'starting');
const minimum = computed(() => connection.minimumVersion.value ?? '');
const version = __APP_VERSION__;
const host = computed(() => (connection.server.value ? new URL(connection.server.value).host : ''));

const working = ref(false);

// The way out of every screen that keeps the pairing: remove the device (on the server when it can be reached) and forget everything here.
async function removeHere() {
  working.value = true;
  await connection.removeFromPhone();
  working.value = false;
}

async function again() {
  if (pairAgain.value) await connection.forgetLocally();
  else await connection.retry();
}
</script>

<template>
  <main class="m-page m-status" :data-kind="kind" data-testid="status-screen">
    <template v-if="kind === 'removed'">
      <h1 class="m-title">{{ t('mobile.status.removedTitle') }}</h1>
      <p class="sub" data-testid="status-text">{{ t('mobile.status.removedText', { host }) }}</p>
    </template>
    <template v-else-if="kind === 'expired'">
      <h1 class="m-title">{{ t('mobile.status.expiredTitle') }}</h1>
      <p class="sub" data-testid="status-text">{{ t('mobile.status.expiredText', { host }) }}</p>
    </template>
    <template v-else-if="kind === 'refused'">
      <h1 class="m-title">{{ t('mobile.status.refusedTitle') }}</h1>
      <p class="sub" data-testid="status-text">{{ t('mobile.status.refusedText', { host }) }}</p>
    </template>
    <template v-else-if="kind === 'tooOld'">
      <h1 class="m-title">{{ t('mobile.status.tooOldTitle') }}</h1>
      <p class="sub" data-testid="status-text">{{ t('mobile.status.tooOldText', { minimum, version }) }}</p>
    </template>
    <template v-else-if="kind === 'terms'">
      <h1 class="m-title">{{ t('mobile.status.termsTitle') }}</h1>
      <p class="sub" data-testid="status-text">{{ t('mobile.status.termsText', { host }) }}</p>
    </template>
    <template v-else>
      <h1 class="m-title">{{ t('mobile.status.unreachableTitle') }}</h1>
      <p class="sub" data-testid="status-text">{{ t('mobile.status.unreachableText', { host }) }}</p>
    </template>
    <button type="button" class="btn" :disabled="busy" data-testid="status-action" @click="again">
      {{ pairAgain ? t('mobile.status.pairAgain') : t('mobile.status.tryAgain') }}
    </button>
    <template v-if="!pairAgain">
      <p class="sub m-hint">{{ t('mobile.status.removeLocalHint') }}</p>
      <button type="button" class="btn ghost" :disabled="working" data-testid="status-remove" @click="removeHere">{{ t('mobile.status.removeLocal') }}</button>
    </template>
  </main>
</template>
