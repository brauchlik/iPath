<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { manager } from '../services';
import { lastPictureError } from '../diagnostics/pictureDiagnostics';

// Test builds only: SettingsScreen imports this file only when __DEBUG_TOOLS__ is true, so the production bundle has neither the fields nor this code.
// Shortens the 30-day lock and the 90-day self-wipe to a few minutes.
const { t } = useI18n();
const asMinutes = (text: string) => (Number(text) > 0 ? Number(text) : null);
const lockMinutes = ref(manager.lockMinutesOverride.value === null ? '' : String(manager.lockMinutesOverride.value));
const wipeMinutes = ref(manager.wipeMinutesOverride.value === null ? '' : String(manager.wipeMinutesOverride.value));
</script>

<template>
  <div>
    <label class="m-label" for="debug-lock">{{ t('mobile.settings.debugLock') }}</label>
    <input id="debug-lock" v-model="lockMinutes" class="inp" type="number" min="1" inputmode="numeric" data-testid="debug-lock" @change="manager.setDebugLockMinutes(asMinutes(lockMinutes))">
    <p class="sub">{{ t('mobile.settings.debugLockHint') }}</p>
    <label class="m-label" for="debug-wipe">{{ t('mobile.settings.debugWipe') }}</label>
    <input id="debug-wipe" v-model="wipeMinutes" class="inp" type="number" min="1" inputmode="numeric" data-testid="debug-wipe" @change="manager.setDebugWipeMinutes(asMinutes(wipeMinutes))">
    <p class="sub">{{ t('mobile.settings.debugWipeHint') }}</p>
    <p class="sub" data-testid="debug-last-picture-error">Last picture error: {{ lastPictureError ?? 'none' }}</p>
  </div>
</template>
