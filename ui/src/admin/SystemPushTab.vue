<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getPushSettings, savePushSettings, type PushSettings, type PushState } from '../api/push';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import TwoFactorGate from '../components/TwoFactorGate.vue';
import SwitchControl from './SwitchControl.vue';
import { failText } from './failText';

// PUSH1: Administration > System > Push notifications (Firebase). Optional and off until switched on here. One block, one Save (with the version of the read; a stale one: 409).
// The service-account key is write-only: this page shows "set" or "not set" and a field (or a file) to replace it, and never has the key again after the save. The 2FA check
// happens when the tab opens (TwoFactorGate, ADMIN2FA2); the server still guards the save.
const { t, locale } = useI18n();
const settings = ref<PushSettings | null>(null);
const failed = ref(false);
const form = ref({ enabled: false, projectId: '' });
const newKey = ref('');
const replacing = ref(false);
const clearing = ref(false);
const saving = ref(false);
const message = ref('');
const bad = ref(false);

const draftOf = (s: PushSettings) => ({ enabled: s.enabled, projectId: s.projectId ?? '' });
const dirty = computed(() => !!settings.value && (JSON.stringify(form.value) !== JSON.stringify(draftOf(settings.value)) || newKey.value !== '' || clearing.value));
const keyShown = computed(() => !!settings.value?.keySet && !clearing.value);
const setOn = computed(() => (settings.value?.keySetOn ? formatDateTime(settings.value.keySetOn, locale.value as Locale) : ''));
const stateTexts: Readonly<Record<PushState, string>> = {
  Off: 'admin.push.state.Off',
  KeyMissing: 'admin.push.state.KeyMissing',
  KeyUnreadable: 'admin.push.state.KeyUnreadable',
  On: 'admin.push.state.On',
};
const stateText = computed(() => t(stateTexts[settings.value?.state ?? 'Off']));
const sourceText = computed(() => {
  const s = settings.value;
  if (!s) return '';
  const fromConfig = s.projectIdSource === 'Configuration' || s.keySource === 'Configuration';
  return fromConfig ? t('admin.push.sourceConfiguration') : '';
});

const fieldErrors: Readonly<Record<string, string>> = {
  'Push.ProjectId': 'admin.push.error.projectId',
  'Push.Key': 'admin.push.error.key',
  'Push.KeyBoth': 'admin.push.error.keyBoth',
  'Push.Incomplete': 'admin.push.error.incomplete',
  'Conflict.Concurrency': 'error.Conflict.Concurrency',
};

onMounted(async () => {
  const result = await getPushSettings();
  if (result.ok) {
    settings.value = result.data;
    form.value = draftOf(result.data);
  } else {
    failed.value = true;
  }
});

// The key file is read in the browser and sent in the save; the text lives in this field only and is dropped after a successful save.
async function pickFile(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0];
  if (file && file.size <= 16384) newKey.value = await file.text();
}

const blank = (text: string) => text.trim() || null;

async function save() {
  if (!settings.value) return;
  message.value = '';
  saving.value = true;
  const result = await savePushSettings({
    version: settings.value.version,
    enabled: form.value.enabled,
    projectId: blank(form.value.projectId),
    serviceAccountKey: newKey.value === '' ? null : newKey.value,
    clearKey: clearing.value,
  });
  saving.value = false;
  bad.value = !result.ok;
  if (!result.ok) {
    const key = fieldErrors[result.code ?? ''];
    message.value = key ? t(key) : failText(t, result);
    return;
  }

  newKey.value = '';
  replacing.value = false;
  clearing.value = false;
  message.value = t('shell.settings.saved');
  settings.value = result.data;
  form.value = draftOf(result.data);
}

function cancel() {
  if (settings.value) form.value = draftOf(settings.value);
  newKey.value = '';
  replacing.value = false;
  clearing.value = false;
  message.value = '';
}
</script>

<template>
  <div data-testid="system-push">
    <p class="intro">{{ t('admin.push.intro') }}</p>
    <p v-if="failed" class="intro bad" role="alert">{{ t('common.error.generic') }}</p>
    <TwoFactorGate v-if="settings">
      <form class="gcard sys" @submit.prevent>
        <div class="sset">
          <h3>{{ t('admin.push.title') }}</h3>
          <p class="hint" data-testid="push-appnote">{{ t('admin.push.appNote') }}</p>
          <p class="hint state" :class="{ bad: settings.state === 'KeyMissing' || settings.state === 'KeyUnreadable' }" data-testid="push-state">{{ stateText }}</p>
          <p v-if="sourceText" class="hint" data-testid="push-source">{{ sourceText }}</p>
          <div class="srow">
            <div class="slab"><b>{{ t('admin.push.enabled') }}</b><small>{{ t('admin.push.enabledHint') }}</small></div>
            <div class="ctl"><SwitchControl v-model="form.enabled" :label="t('admin.push.enabled')" testid="push-enabled" /></div>
          </div>
          <div class="srow">
            <div class="slab"><b>{{ t('admin.push.projectId') }}</b><small>{{ t('admin.push.projectIdHint') }}</small></div>
            <div class="ctl"><input v-model="form.projectId" class="wide" maxlength="40" autocomplete="off" :aria-label="t('admin.push.projectId')" data-testid="push-project-id"></div>
          </div>
          <div class="srow">
            <div class="slab"><b>{{ t('admin.push.key') }}</b><small>{{ t('admin.push.keyHint') }}</small></div>
            <div class="ctl keyctl">
              <template v-if="keyShown && !replacing">
                <span data-testid="push-key-state">●●●●●● {{ t('admin.push.keySet', { when: setOn }) }}</span>
                <button type="button" class="abtn sm" data-testid="push-key-replace" @click="replacing = true">{{ t('admin.push.replace') }}</button>
                <button type="button" class="abtn sm" data-testid="push-key-clear" @click="clearing = true">{{ t('admin.push.remove') }}</button>
              </template>
              <template v-else>
                <span v-if="clearing" data-testid="push-key-state">{{ t('admin.push.keyRemoving') }}</span>
                <span v-else-if="!settings.keySet" data-testid="push-key-state">{{ t('admin.push.keyNotSet') }}</span>
                <template v-if="!clearing">
                  <textarea
                    v-model="newKey" rows="4" class="keybox" spellcheck="false" autocomplete="off"
                    :placeholder="t('admin.push.keyNew')" :aria-label="t('admin.push.keyNew')" data-testid="push-key"
                  />
                  <input type="file" accept=".json,application/json" :aria-label="t('admin.push.keyFile')" data-testid="push-key-file" @change="pickFile">
                </template>
                <button v-if="clearing" type="button" class="abtn sm" @click="clearing = false">{{ t('admin.push.keep') }}</button>
              </template>
            </div>
          </div>
          <div class="actions">
            <span v-if="message" class="out" :class="{ bad }" role="status" data-testid="push-message">{{ message }}</span>
            <button type="button" class="abtn" :disabled="!dirty || saving" data-testid="push-cancel" @click="cancel">{{ t('common.cancel') }}</button>
            <button type="button" class="abtn primary" :disabled="!dirty || saving" data-testid="push-save" @click="save">{{ t('common.save') }}</button>
          </div>
        </div>
      </form>
    </TwoFactorGate>
  </div>
</template>

<style scoped>
.intro { margin: 0 0 12px; color: var(--text-2); font-size: 13px; line-height: 1.5; }
.bad { color: var(--bad); }
.sset { padding: 6px 0 4px; }
.sset h3 { margin: 10px 18px 2px; font-size: 12px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); }
.hint { margin: 4px 18px 8px; color: var(--text-3); font-size: 12.5px; line-height: 1.45; }
.hint.state { color: var(--text-2); font-weight: 600; }
.hint.state.bad { color: var(--bad); }
.srow { display: flex; align-items: center; gap: 24px; padding: 11px 18px; border-bottom: 1px solid var(--line); }
.srow .slab { flex: 1; min-width: 0; }
.srow .slab b { display: block; font-weight: 600; }
.srow .slab small { display: block; color: var(--text-3); font-size: 12.5px; margin-top: 2px; line-height: 1.45; }
.srow .ctl { flex: none; display: flex; align-items: center; gap: 6px; color: var(--text-2); font-size: 13px; max-width: 60%; }
.srow .ctl input:not([type=checkbox]):not([type=file]), .keybox { border: 1px solid var(--line); border-radius: 6px; padding: 6px 9px; background: var(--surface-2); color: var(--text); font: inherit; font-size: 13px; min-width: 0; }
.srow .ctl input.wide { width: 320px; max-width: 100%; }
.keyctl { flex-wrap: wrap; justify-content: flex-end; }
.keybox { width: 320px; max-width: 100%; font-family: ui-monospace, monospace; resize: vertical; }
.actions { display: flex; align-items: center; justify-content: flex-end; gap: 8px; padding: 10px 18px 6px; }
.out { margin: 0 auto 0 0; color: var(--text-2); font-size: 13px; }
.out.bad { color: var(--bad); }
@media (max-width: 600px) {
  .srow { flex-direction: column; align-items: stretch; gap: 8px; }
  .srow .ctl { max-width: 100%; }
  .keyctl { justify-content: flex-start; }
}
</style>
