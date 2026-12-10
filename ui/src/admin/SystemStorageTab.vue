<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { ensureTwoFactor } from '../account/stepUp';
import { checkStorageProfile, deleteStorageProfile, getStorageSettings, setStorageDefault, type StorageCheckResult, type StorageProfile, type StorageSettings } from '../api/storage';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import StorageProfileEditor from './StorageProfileEditor.vue';
import { checkText, isConflict, problemText, statusText, typeText } from './storageText';

// STORE1: Administration > System > Storage (system admins). The profiles (named places where files are kept), the editor of one profile, and
// the server default. Everything carries the version of the last read; every answer that changes something is the whole settings object and
// replaces the local one. The server decides every call.
const { t, te } = useI18n();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const settings = ref<StorageSettings | null>(null);
const editing = ref<{ id: string | null; type: string; key: number } | null>(null);
const newType = ref('');
const removing = ref<StorageProfile | null>(null);
const message = ref('');
const bad = ref(false);
const stale = ref(false);
const rowCheck = ref<{ id: string; result: StorageCheckResult } | null>(null);
const checkingId = ref('');
const defaultChoice = ref('');
const savingDefault = ref(false);
let counter = 0;

// STORE4: how long the oldest pending upload has waited (minutes, hours or days).
function uploadAge(oldestOn: string | null): string {
  const minutes = oldestOn ? Math.max(0, Math.floor((Date.now() - new Date(oldestOn).getTime()) / 60000)) : 0;
  if (minutes < 60) return t('admin.storage.ageMinutes', { n: minutes });
  if (minutes < 60 * 48) return t('admin.storage.ageHours', { n: Math.floor(minutes / 60) });
  return t('admin.storage.ageDays', { n: Math.floor(minutes / 1440) });
}

const defaultOptions = computed(() => settings.value?.profiles.filter((p) => p.canBeDefault) ?? []);
const currentChoice = computed(() => (settings.value?.defaultSource === 'settings' ? settings.value.defaultProfile : ''));
const defaultDirty = computed(() => defaultChoice.value !== currentChoice.value);
const communityNames = (p: StorageProfile) => p.communities.map((c) => c.name).join(', ') || '–';

function accept(next: StorageSettings) {
  settings.value = next;
  newType.value = next.types.some((x) => x.name === newType.value) ? newType.value : (next.types[0]?.name ?? '');
}

watch(currentChoice, (value) => { defaultChoice.value = value; });

function info(text: string) {
  bad.value = false;
  stale.value = false;
  message.value = text;
}

function fail(failure: Parameters<typeof problemText>[1]) {
  bad.value = true;
  stale.value = isConflict(failure);
  message.value = problemText(t, failure);
}

async function load() {
  const result = await getStorageSettings();
  if (result.ok) {
    accept(result.data);
    defaultChoice.value = currentChoice.value;
    status.value = 'ready';
  } else {
    status.value = 'error';
  }
}

async function reload() {
  message.value = '';
  stale.value = false;
  await load();
}

// ADMIN2FA2: saving a profile is a sensitive function, so the 2FA check is made when the editor opens, before anything is typed. A profile from the
// server configuration is only viewed (reading stays free).
async function openEditor(id: string | null, type: string, sensitive = true) {
  if (sensitive && !(await ensureTwoFactor())) return;
  counter += 1;
  editing.value = { id, type, key: counter };
  message.value = '';
}

async function checkRow(p: StorageProfile) {
  checkingId.value = p.id;
  rowCheck.value = null;
  const result = await checkStorageProfile(p.id);
  checkingId.value = '';
  if (result.ok) rowCheck.value = { id: p.id, result: result.data };
  else fail(result);
}

async function confirmRemove() {
  const profile = removing.value;
  removing.value = null;
  if (!profile || !settings.value) return;
  const result = await deleteStorageProfile(profile.id, settings.value.version);
  if (!result.ok) {
    fail(result);
    return;
  }

  accept(result.data);
  if (editing.value?.id === profile.id) editing.value = null;
  info(t('admin.storage.removed', { id: profile.id }));
}

// ADMIN2FA2: choosing the default is sensitive: the check is made when the choice is changed; without it the choice goes back.
async function chooseDefault() {
  if (!(await ensureTwoFactor())) defaultChoice.value = currentChoice.value;
}

async function saveDefault() {
  if (!settings.value) return;
  savingDefault.value = true;
  const result = await setStorageDefault(settings.value.version, defaultChoice.value === '' ? null : defaultChoice.value);
  savingDefault.value = false;
  if (!result.ok) {
    fail(result);
    return;
  }

  accept(result.data);
  defaultChoice.value = currentChoice.value;
  info(t('admin.storage.defaultSaved'));
}

function editorDone() {
  editing.value = null;
  info(t('admin.storage.saved'));
}

onMounted(load);
</script>

<template>
  <section class="gcard storage" data-testid="system-storage">
    <div class="shead">
      <h2>{{ t('admin.storage.title') }}</h2>
    </div>
    <p class="intro">{{ t('admin.storage.intro') }}</p>
    <p v-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-else-if="status === 'loading' || !settings" class="intro" aria-busy="true">{{ t('common.loading') }}</p>
    <template v-else>
      <p v-if="message" class="msg note" :class="bad ? 'bad' : 'ok'" :role="bad ? 'alert' : 'status'" data-testid="storage-message-page">
        <span>{{ message }}</span>
        <button v-if="stale" type="button" class="sbtn" data-testid="storage-page-reload" @click="reload">{{ t('admin.storage.reload') }}</button>
      </p>

      <div class="scrollx">
        <table class="admintable" data-testid="storage-list">
          <thead>
            <tr>
              <th scope="col">{{ t('admin.storage.colId') }}</th>
              <th scope="col">{{ t('admin.storage.colType') }}</th>
              <th scope="col">{{ t('admin.storage.colStatus') }}</th>
              <th scope="col">{{ t('admin.storage.colFiles') }}</th>
              <th scope="col">{{ t('admin.storage.colCommunities') }}</th>
              <th scope="col"><span class="sr-only">{{ t('admin.storage.colActions') }}</span></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="p in settings.profiles" :key="p.id" :data-profile="p.id" data-testid="storage-row">
              <td>
                <b>{{ p.id }}</b>
                <span v-if="p.isDefault" class="chip" data-testid="storage-mark-default">{{ t('admin.storage.markDefault') }}</span>
                <span v-if="p.source === 'configuration'" class="chip" data-testid="storage-mark-configuration">{{ t('admin.storage.markConfiguration') }}</span>
              </td>
              <td>{{ typeText(t, te, p.type) }}</td>
              <td data-testid="storage-status" :class="{ warn: p.status !== 'ready' }">
                {{ statusText(t, p.status) }}
                <small v-if="p.sync && (p.sync.pending > 0 || p.sync.failed > 0)" class="syncline" :class="{ warn: p.sync.failed > 0 }" data-testid="storage-sync">
                  {{ t('admin.storage.sync', { pending: p.sync.pending, failed: p.sync.failed }) }}<template v-if="p.sync.lastError"> ({{ p.sync.lastError }})</template>
                </small>
                <small v-if="p.uploads && p.uploads.pending > 0" class="syncline" :class="{ warn: p.uploads.failed > 0 }" data-testid="storage-uploads">
                  {{ t('admin.storage.uploads', { pending: p.uploads.pending, age: uploadAge(p.uploads.oldestOn), failed: p.uploads.failed }) }}
                </small>
              </td>
              <td data-testid="storage-files">{{ p.blobs }}</td>
              <td data-testid="storage-communities">{{ communityNames(p) }}</td>
              <td class="acts">
                <button type="button" class="sbtn sm" data-testid="storage-edit" @click="openEditor(p.id, p.type, p.source !== 'configuration')">{{ p.source === 'configuration' ? t('admin.storage.actionView') : t('admin.storage.actionEdit') }}</button>
                <button type="button" class="sbtn sm" :disabled="checkingId === p.id" data-testid="storage-check" @click="checkRow(p)">{{ checkingId === p.id ? t('admin.storage.checking') : t('admin.storage.actionCheck') }}</button>
                <button v-if="p.source === 'settings'" type="button" class="sbtn dng sm" data-testid="storage-remove" @click="removing = p">{{ t('admin.storage.actionRemove') }}</button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <p v-if="rowCheck" class="rowcheck" :class="rowCheck.result.ok ? 'okc' : 'badc'" role="status" data-testid="storage-row-check"><b>{{ rowCheck.id }}</b>: {{ checkText(t, rowCheck.result) }}</p>

      <div class="addrow">
        <select v-model="newType" class="inp sel" :aria-label="t('admin.storage.addTypeLabel')" data-testid="storage-add-type">
          <option v-for="x in settings.types" :key="x.name" :value="x.name">{{ typeText(t, te, x.name) }}</option>
        </select>
        <button type="button" class="sbtn pri" :disabled="!newType" data-testid="storage-add" @click="openEditor(null, newType)">{{ t('admin.storage.add') }}</button>
      </div>

      <StorageProfileEditor
        v-if="editing" :key="editing.key" :settings="settings" :profile-id="editing.id" :new-type="editing.type"
        @settings="accept" @done="editorDone" @cancel="editing = null" @reload="reload"
      />

      <div class="deflt" data-testid="storage-default">
        <h3>{{ t('admin.storage.defaultTitle') }}</h3>
        <p class="hintline">{{ t('admin.storage.defaultCurrent', { id: settings.defaultProfile, source: settings.defaultSource === 'settings' ? t('admin.storage.defaultSourceSettings') : t('admin.storage.defaultSourceConfiguration') }) }}</p>
        <div class="addrow">
          <select v-model="defaultChoice" class="inp sel" :aria-label="t('admin.storage.defaultSelect')" data-testid="storage-default-select" @change="chooseDefault">
            <option value="">{{ t('admin.storage.defaultUseConfiguration') }}</option>
            <option v-for="p in defaultOptions" :key="p.id" :value="p.id">{{ p.id }} ({{ typeText(t, te, p.type) }})</option>
          </select>
          <button type="button" class="sbtn pri" :disabled="!defaultDirty || savingDefault" data-testid="storage-default-save" @click="saveDefault">{{ t('admin.storage.defaultSave') }}</button>
        </div>
        <p class="hintline">{{ t('admin.storage.defaultHint') }}</p>
        <p class="hintline">{{ t('admin.storage.defaultTypesNote') }}</p>
      </div>
    </template>

    <ConfirmDialog
      v-if="removing" :title="t('admin.storage.removeTitle')" :message="t('admin.storage.removeMessage', { id: removing.id })"
      :confirm-label="t('admin.storage.actionRemove')" @confirm="confirmRemove" @cancel="removing = null"
    />
  </section>
</template>

<style scoped>
.storage { min-width: 0; }
.shead { padding: 10px 14px; border-bottom: 1px solid var(--line); }
.shead h2 { margin: 0; font-size: 15px; font-weight: 600; }
.intro { margin: 0; padding: 12px 14px; font-size: 13px; color: var(--text-2); }
.msg { margin: 0 14px 12px; align-items: center; justify-content: space-between; flex-wrap: wrap; }
.scrollx { position: relative; overflow-x: auto; }
.chip { display: inline-block; margin: 0 0 2px 6px; padding: 1px 7px; border: 1px solid var(--line); border-radius: 10px; font-size: 12px; cursor: default; }
.warn { color: var(--bad); }
.syncline { display: block; color: var(--text-3); }
.acts { white-space: nowrap; }
.rowcheck { margin: 8px 14px 0; font-size: 13px; overflow-wrap: anywhere; }
.okc { color: var(--ok); }
.badc { color: var(--bad); }
.addrow { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; padding: 10px 14px; }
.sel { width: auto; max-width: 100%; min-width: 0; }
.deflt { border-top: 1px solid var(--line); padding-bottom: 6px; }
.deflt h3 { margin: 12px 14px 2px; font-size: 12px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); }
.deflt .hintline { margin: 4px 14px; }
</style>
