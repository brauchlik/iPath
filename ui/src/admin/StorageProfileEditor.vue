<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { checkStorageForm, checkStorageProfile, saveStorageProfile, setStorageCommunities, type StorageCheckResult, type StorageSettings } from '../api/storage';
import StickySaveBar from '../components/StickySaveBar.vue';
import SwitchControl from './SwitchControl.vue';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { checkText, fieldHintText, fieldText, isConflict, problemText, secretHintText, secretLabelText, typeText } from './storageText';

// STORE1: one storage profile, new or existing. The fields come from the server's description of the type, so a later type needs only
// texts. The secret is write-only: typed text replaces, nothing keeps the stored one. A profile from the server configuration is read-only
// (only the communities that use it can be chosen). Save sends the profile (when something changed) and then the communities; every answer
// is the whole settings object and goes up through `settings`. The server decides every call.
const props = defineProps<{ settings: StorageSettings; profileId: string | null; newType: string }>();
const emit = defineEmits<{ settings: [settings: StorageSettings]; done: []; cancel: []; reload: [] }>();
const { t, te, locale } = useI18n();

// Set once a new profile has been saved (the id is then fixed, and Save only sends what changed since).
const created = ref(false);
const id = ref(props.profileId ?? '');
const existing = computed(() => props.settings.profiles.find((p) => p.id === id.value) ?? null);
const isNew = computed(() => props.profileId === null && !created.value);
const type = computed(() => existing.value?.type ?? props.newType);
const typeInfo = computed(() => props.settings.types.find((x) => x.name === type.value) ?? null);
const readOnly = computed(() => existing.value?.source === 'configuration');
const typeFields = computed(() => typeInfo.value?.fields ?? []);

// A switch (kind Flag) is on unless the profile says "false" (a profile saved before the switch existed has no value).
const initial = (f: { name: string; kind: string }) => existing.value?.fields[f.name] ?? (f.kind === 'Flag' ? 'true' : '');
const values = ref<Record<string, string>>(Object.fromEntries((typeFields.value).map((f) => [f.name, initial(f)])));
const secret = ref('');
const replacing = ref(false);
const chosen = ref(new Set<string>((existing.value?.communities ?? []).map((c) => c.id)));
const search = ref('');
const result = ref<StorageCheckResult | null>(null);
const checking = ref(false);
const saving = ref(false);
const message = ref('');
const bad = ref(false);
const conflict = ref(false);

const hasSecret = computed(() => typeInfo.value?.hasSecret ?? false);
const secretInput = computed(() => hasSecret.value && !readOnly.value && (replacing.value || !existing.value?.secretSet || existing.value.secretUnreadable));
const setOn = computed(() => (existing.value?.secretSetOn ? formatDateTime(existing.value.secretSetOn, locale.value as Locale) : ''));
const idOk = computed(() => /^[a-z0-9-]+$/.test(id.value));
const visibleCommunities = computed(() => {
  const needle = search.value.trim().toLowerCase();
  return props.settings.allCommunities.filter((c) => !needle || c.name.toLowerCase().includes(needle));
});

const trimmed = () => Object.fromEntries(typeFields.value.map((f) => [f.name, (values.value[f.name] ?? '').trim()]));
const fieldsChanged = () => typeFields.value.some((f) => (values.value[f.name] ?? '').trim() !== initial(f));
const communitiesChanged = (current: StorageSettings) => {
  const was = new Set((current.profiles.find((p) => p.id === id.value)?.communities ?? []).map((c) => c.id));
  return was.size !== chosen.value.size || [...chosen.value].some((x) => !was.has(x));
};

const usesOther = (storageProfile: string | null) => (storageProfile && storageProfile !== id.value ? t('admin.storage.communityUses', { profile: storageProfile }) : '');

function toggle(communityId: string, on: boolean) {
  const next = new Set(chosen.value);
  if (on) next.add(communityId);
  else next.delete(communityId);
  chosen.value = next;
}

function fail(text: string, isStale = false) {
  bad.value = true;
  message.value = text;
  conflict.value = isStale;
}

// What is typed is checked before anything is saved; a profile from the configuration is checked as it is.
async function check() {
  result.value = null;
  message.value = '';
  conflict.value = false;
  if (readOnly.value) {
    checking.value = true;
    const answer = await checkStorageProfile(id.value);
    checking.value = false;
    if (answer.ok) result.value = answer.data;
    else fail(problemText(t, answer));
    return;
  }

  if (!idOk.value) return fail(t('admin.storage.errorId'));
  checking.value = true;
  const answer = await checkStorageForm({ id: id.value, type: type.value, fields: trimmed(), secret: secret.value.trim() === '' ? null : secret.value.trim() });
  checking.value = false;
  if (answer.ok) result.value = answer.data;
  else fail(problemText(t, answer), isConflict(answer));
}

async function save() {
  message.value = '';
  bad.value = false;
  conflict.value = false;
  let current = props.settings;
  if (!readOnly.value) {
    if (!idOk.value) return fail(t('admin.storage.errorId'));
    if (isNew.value && current.profiles.some((p) => p.id === id.value)) return fail(t('admin.storage.errorIdTaken'));
    if (typeFields.value.some((f) => f.required && (values.value[f.name] ?? '').trim() === '')) return fail(t('admin.storage.errorRequired'));
    if (hasSecret.value && !existing.value?.secretSet && secret.value.trim() === '') return fail(t('admin.storage.errorSecretRequired'));
  }

  saving.value = true;
  if (!readOnly.value && (!existing.value || fieldsChanged() || secret.value.trim() !== '')) {
    const answer = await saveStorageProfile(id.value, {
      version: current.version,
      type: type.value,
      fields: trimmed(),
      secret: secret.value.trim() === '' ? null : secret.value.trim(),
      clearSecret: false,
    });
    if (!answer.ok) {
      saving.value = false;
      return fail(problemText(t, answer), isConflict(answer));
    }

    current = answer.data;
    created.value = true;
    secret.value = '';
    replacing.value = false;
    emit('settings', current);
  }

  if (communitiesChanged(current)) {
    const answer = await setStorageCommunities(id.value, [...chosen.value]);
    if (!answer.ok) {
      saving.value = false;
      return fail(problemText(t, answer));
    }

    emit('settings', answer.data);
  }

  saving.value = false;
  emit('done');
}
</script>

<template>
  <form class="editor" data-testid="storage-editor" @submit.prevent>
    <h3>{{ isNew ? t('admin.storage.editorNew') : readOnly ? t('admin.storage.editorView', { id }) : t('admin.storage.editorEdit', { id }) }}</h3>
    <p v-if="readOnly" class="note warn" data-testid="storage-readonly">{{ t('admin.storage.readOnlyNote') }}</p>
    <p v-if="!typeInfo" class="note bad" role="alert">{{ t('admin.storage.statusTypeUnknown') }}: {{ type }}</p>

    <div class="field">
      <div class="lbl"><label for="storage-id">{{ t('admin.storage.idLabel') }}</label><span class="hint">{{ t('admin.storage.idHint') }}</span></div>
      <input id="storage-id" v-model="id" class="inp" maxlength="40" autocomplete="off" :readonly="!isNew" data-testid="storage-id">
    </div>
    <div class="field">
      <div class="lbl"><label for="storage-type">{{ t('admin.storage.typeLabel') }}</label></div>
      <input id="storage-type" class="inp" :value="typeText(t, te, type)" readonly data-testid="storage-type">
    </div>

    <div v-for="f in typeFields" :key="f.name" class="field">
      <label v-if="f.kind === 'Flag'" class="cm">
        <SwitchControl :model-value="values[f.name] !== 'false'" :label="fieldText(t, te, type, f.name)" :disabled="readOnly" :testid="`storage-field-${f.name}`" @update:model-value="values[f.name] = $event ? 'true' : 'false'" />
        <span>{{ fieldText(t, te, type, f.name) }}</span>
      </label>
      <div v-if="f.kind !== 'Flag'" class="lbl"><label :for="`storage-field-${f.name}`">{{ fieldText(t, te, type, f.name) }}<template v-if="f.required"> *</template></label></div>
      <input v-if="f.kind !== 'Flag'" :id="`storage-field-${f.name}`" v-model="values[f.name]" class="inp" :maxlength="f.maxLength || undefined" autocomplete="off" :readonly="readOnly" :data-testid="`storage-field-${f.name}`">
      <p v-if="fieldHintText(t, te, type, f.name)" class="hintline">{{ fieldHintText(t, te, type, f.name) }}</p>
    </div>

    <div v-if="hasSecret && !readOnly" class="field">
      <div class="lbl"><label for="storage-secret">{{ secretLabelText(t, te, type) }}</label></div>
      <p v-if="existing?.secretUnreadable" class="note bad" role="alert" data-testid="storage-secret-lost">{{ t('admin.storage.secretUnreadable') }}</p>
      <p v-else-if="existing?.secretSet && !replacing" class="state" data-testid="storage-secret-state">
        ●●●●●● {{ t('admin.storage.secretSet', { when: setOn }) }}
        <button type="button" class="sbtn" data-testid="storage-secret-replace" @click="replacing = true">{{ t('admin.storage.secretReplace') }}</button>
      </p>
      <template v-if="secretInput">
        <textarea id="storage-secret" v-model="secret" class="inp mono" rows="6" spellcheck="false" autocomplete="new-password" data-testid="storage-secret" />
        <button v-if="replacing && !existing?.secretUnreadable" type="button" class="sbtn" data-testid="storage-secret-keep" @click="replacing = false; secret = ''">{{ t('admin.storage.secretKeep') }}</button>
      </template>
      <p class="hintline">{{ secretHintText(t, te, type) }} {{ t('admin.storage.secretWriteOnly') }}</p>
    </div>

    <div v-if="type === 'GoogleDrive'" class="help" data-testid="storage-help-googledrive">
      <b>{{ t('admin.storage.helpGoogleDriveTitle') }}</b>
      <ul>
        <li>{{ t('admin.storage.helpGoogleDriveStep1') }}</li>
        <li>{{ t('admin.storage.helpGoogleDriveStep2') }}</li>
        <li>{{ t('admin.storage.helpGoogleDriveStep3') }}</li>
        <li>{{ t('admin.storage.helpGoogleDriveStep4') }}</li>
      </ul>
      <p class="note warn" data-testid="storage-help-sharing">{{ t('admin.storage.helpGoogleDriveSharing') }}</p>
      <p class="note warn" data-testid="storage-help-casejson">{{ t('admin.storage.helpGoogleDriveCaseJson') }}</p>
    </div>

    <fieldset class="field comm">
      <legend>{{ t('admin.storage.communitiesLabel') }}</legend>
      <p class="hintline">{{ t('admin.storage.communitiesHint') }}</p>
      <input v-model="search" class="inp" type="search" :aria-label="t('admin.storage.communitiesSearch')" :placeholder="t('admin.storage.communitiesSearch')" data-testid="storage-community-search">
      <div class="list" data-testid="storage-community-list">
        <p v-if="visibleCommunities.length === 0" class="hintline">{{ t('admin.storage.communitiesNoMatch') }}</p>
        <label v-for="c in visibleCommunities" :key="c.id" class="cm">
          <input type="checkbox" :checked="chosen.has(c.id)" :data-testid="`storage-community-${c.id}`" @change="toggle(c.id, ($event.target as HTMLInputElement).checked)">
          <span>{{ c.name }} <small v-if="usesOther(c.storageProfile)">{{ usesOther(c.storageProfile) }}</small></span>
        </label>
      </div>
    </fieldset>

    <div class="checkrow">
      <button type="button" class="sbtn" :disabled="checking || !typeInfo" data-testid="storage-check-editor" @click="check">{{ checking ? t('admin.storage.checking') : t('admin.storage.checkProfile') }}</button>
      <span v-if="result" class="res" :class="result.ok ? 'okc' : 'badc'" role="status" data-testid="storage-check-result">{{ checkText(t, result) }}</span>
    </div>
    <p v-if="conflict" class="hintline"><button type="button" class="sbtn" data-testid="storage-reload" @click="emit('reload')">{{ t('admin.storage.reload') }}</button></p>

    <StickySaveBar
      :dirty="true" always :saving="saving" :message="message" :failed="bad" save-testid="storage-save" cancel-testid="storage-cancel"
      message-testid="storage-message" @save="save" @cancel="emit('cancel')"
    />
  </form>
</template>

<style scoped>
.editor { padding: 6px 18px 12px; border-top: 1px solid var(--line); min-width: 0; }
.editor h3 { margin: 10px 0 8px; font-size: 12px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); }
.editor .inp { max-width: 100%; }
.mono { font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; }
.state { margin: 0 0 6px; display: flex; flex-wrap: wrap; align-items: center; gap: 8px; font-size: 13px; color: var(--text-2); }
.help { margin: 0 0 14px; font-size: 13px; color: var(--text-2); }
.help ul { margin: 6px 0 10px; padding-left: 20px; line-height: 1.45; }
.help .note { margin-bottom: 0; }
.comm { border: 0; padding: 0; margin: 0 0 14px; min-width: 0; }
.comm legend { font-size: 12.5px; color: var(--text-2); padding: 0; margin-bottom: 4px; }
.list { max-height: 220px; overflow: auto; border: 1px solid var(--line); border-radius: 6px; padding: 6px 10px; margin-top: 6px; }
.cm { display: flex; align-items: center; gap: 10px; padding: 2px 0; overflow-wrap: anywhere; }
.cm small { color: var(--text-3); }
.checkrow { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; margin-bottom: 8px; }
.res { font-size: 13px; overflow-wrap: anywhere; }
.okc { color: var(--ok); }
.badc { color: var(--bad); }
</style>
