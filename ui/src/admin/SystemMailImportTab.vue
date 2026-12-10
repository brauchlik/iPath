<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { ensureTwoFactor } from '../account/stepUp';
import { checkMailbox, deleteMailbox, fetchEmailImportNow, getEmailImport, type EmailImportSettings, type Mailbox } from '../api/emailImport';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import EmailImportLog from './EmailImportLog.vue';
import MailboxEditor from './MailboxEditor.vue';
import { checkText, isStale, problemText, runText } from './emailImportText';

// EMAILIN1: Administration › System › Mail import (system admins). The mailboxes cases are made from, the editor of one (opened only after the 2FA
// check: saving is a sensitive function), "Check mailbox", "Fetch now" and the log. Every answer that changes something is the whole settings object
// and replaces the local one. The server decides every call.
const { t, locale } = useI18n();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const settings = ref<EmailImportSettings | null>(null);
const editing = ref<{ id: string | null; key: number } | null>(null);
const removing = ref<Mailbox | null>(null);
const message = ref('');
const bad = ref(false);
const stale = ref(false);
const rowCheck = ref<{ id: string; ok: boolean; text: string } | null>(null);
const checkingId = ref('');
const fetching = ref(false);
const logRefresh = ref(0);
let counter = 0;
let timer: number | undefined;

const mailboxIds = computed(() => settings.value?.mailboxes.map((m) => m.id) ?? []);

function info(text: string) {
  bad.value = false;
  stale.value = false;
  message.value = text;
}

function fail(failure: Parameters<typeof problemText>[1]) {
  bad.value = true;
  stale.value = isStale(failure);
  message.value = problemText(t, failure);
}

async function load() {
  const result = await getEmailImport();
  if (result.ok) {
    settings.value = result.data;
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

async function openEditor(id: string | null) {
  if (!(await ensureTwoFactor())) return;
  counter += 1;
  editing.value = { id, key: counter };
  message.value = '';
}

async function check(m: Mailbox) {
  checkingId.value = m.id;
  rowCheck.value = null;
  const result = await checkMailbox(m.id);
  checkingId.value = '';
  if (result.ok) rowCheck.value = { id: m.id, ok: result.data.ok, text: checkText(t, result.data.code, result.data.messages) };
  else fail(result);
}

async function confirmRemove() {
  const mailbox = removing.value;
  removing.value = null;
  if (!mailbox || !settings.value) return;
  if (!(await ensureTwoFactor())) return;
  const result = await deleteMailbox(mailbox.id, settings.value.version);
  if (!result.ok) return fail(result);
  settings.value = result.data;
  if (editing.value?.id === mailbox.id) editing.value = null;
  info(t('admin.mailimport.removed', { id: mailbox.id }));
}

// The import host runs the pass in the background: the page asks again a little later for the statuses and the log.
async function fetchNow() {
  fetching.value = true;
  const result = await fetchEmailImportNow();
  if (!result.ok) {
    fetching.value = false;
    return fail(result);
  }

  info(t('admin.mailimport.fetchStarted'));
  timer = window.setTimeout(async () => {
    await load();
    logRefresh.value += 1;
    fetching.value = false;
  }, 6000);
}

function editorDone() {
  editing.value = null;
  info(t('admin.mailimport.saved'));
}

const lastRun = (m: Mailbox) => (m.status?.lastRunOn ? formatDateTime(m.status.lastRunOn, locale.value as Locale) : '');

onMounted(load);
onBeforeUnmount(() => window.clearTimeout(timer));
</script>

<template>
  <section class="gcard mailimport" data-testid="system-mailimport">
    <div class="shead">
      <h2>{{ t('admin.mailimport.title') }}</h2>
    </div>
    <p class="intro">{{ t('admin.mailimport.intro') }}</p>
    <p class="intro">{{ t('admin.mailimport.privacy') }}</p>
    <p v-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-else-if="status === 'loading' || !settings" class="intro" aria-busy="true">{{ t('common.loading') }}</p>
    <template v-else>
      <p v-if="message" class="msg note" :class="bad ? 'bad' : 'ok'" :role="bad ? 'alert' : 'status'" data-testid="mailimport-message-page">
        <span>{{ message }}</span>
        <button v-if="stale" type="button" class="sbtn" data-testid="mailimport-page-reload" @click="reload">{{ t('admin.mailimport.reload') }}</button>
      </p>

      <div class="scrollx">
        <table class="admintable" data-testid="mailimport-list">
          <thead>
            <tr>
              <th scope="col">{{ t('admin.mailimport.colMailbox') }}</th>
              <th scope="col">{{ t('admin.mailimport.colGroup') }}</th>
              <th scope="col">{{ t('admin.mailimport.colMode') }}</th>
              <th scope="col">{{ t('admin.mailimport.colLastRun') }}</th>
              <th scope="col"><span class="sr-only">{{ t('admin.mailimport.colActions') }}</span></th>
            </tr>
          </thead>
          <tbody>
            <tr v-if="settings.mailboxes.length === 0"><td colspan="5">{{ t('admin.mailimport.none') }}</td></tr>
            <tr v-for="m in settings.mailboxes" :key="m.id" :data-mailbox="m.id" data-testid="mailimport-row">
              <td>
                <b>{{ m.name }}</b> <small>({{ m.id }})</small>
                <span v-if="!m.enabled" class="chip">{{ t('admin.mailimport.off') }}</span>
                <small class="line">{{ m.userName }} @ {{ m.host }}</small>
              </td>
              <td>{{ m.defaultGroupName ?? '–' }}</td>
              <td>
                {{ m.publishDirectly ? t('admin.mailimport.modePublish') : t('admin.mailimport.modeDraft') }}
                <small class="line">{{ m.requireSenderCheck ? t('admin.mailimport.modeChecked') : t('admin.mailimport.modeUnchecked') }}</small>
              </td>
              <td data-testid="mailimport-lastrun" :class="{ warn: m.status && m.status.lastResult !== 'Ok' }">
                <template v-if="m.status">{{ runText(t, m.status.lastResult) }}<small class="line">{{ lastRun(m) }}</small></template>
                <template v-else>–</template>
              </td>
              <td class="acts">
                <button type="button" class="sbtn sm" data-testid="mailimport-edit" @click="openEditor(m.id)">{{ t('admin.mailimport.actionEdit') }}</button>
                <button type="button" class="sbtn sm" :disabled="checkingId === m.id" data-testid="mailimport-check-row" @click="check(m)">{{ checkingId === m.id ? t('admin.mailimport.checking') : t('admin.mailimport.actionCheck') }}</button>
                <button type="button" class="sbtn dng sm" data-testid="mailimport-remove" @click="removing = m">{{ t('admin.mailimport.actionRemove') }}</button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <p v-if="rowCheck" class="rowcheck" :class="rowCheck.ok ? 'okc' : 'badc'" role="status" data-testid="mailimport-row-check"><b>{{ rowCheck.id }}</b>: {{ rowCheck.text }}</p>

      <div class="addrow">
        <button type="button" class="sbtn pri" data-testid="mailimport-add" @click="openEditor(null)">{{ t('admin.mailimport.add') }}</button>
        <button type="button" class="sbtn" :disabled="fetching || settings.running" data-testid="mailimport-fetch" @click="fetchNow">{{ fetching || settings.running ? t('admin.mailimport.fetching') : t('admin.mailimport.fetchNow') }}</button>
      </div>

      <MailboxEditor
        v-if="editing" :key="editing.key" :settings="settings" :mailbox-id="editing.id"
        @settings="settings = $event" @done="editorDone" @cancel="editing = null" @reload="reload"
      />

      <EmailImportLog :mailbox-ids="mailboxIds" :refresh="logRefresh" />
    </template>

    <ConfirmDialog
      v-if="removing" :title="t('admin.mailimport.removeTitle')" :message="t('admin.mailimport.removeMessage', { id: removing.id })"
      :confirm-label="t('admin.mailimport.actionRemove')" @confirm="confirmRemove" @cancel="removing = null"
    />
  </section>
</template>

<style scoped>
.mailimport { min-width: 0; }
.shead { padding: 10px 14px; border-bottom: 1px solid var(--line); }
.shead h2 { margin: 0; font-size: 15px; font-weight: 600; }
.intro { margin: 0; padding: 10px 14px 0; font-size: 13px; color: var(--text-2); line-height: 1.5; }
.msg { margin: 10px 14px 12px; align-items: center; justify-content: space-between; flex-wrap: wrap; }
.scrollx { position: relative; overflow-x: auto; margin-top: 10px; }
.chip { display: inline-block; margin: 0 0 2px 6px; padding: 1px 7px; border: 1px solid var(--line); border-radius: 10px; font-size: 12px; }
.line { display: block; color: var(--text-3); }
.warn { color: var(--bad); }
.acts { white-space: nowrap; }
.rowcheck { margin: 8px 14px 0; font-size: 13px; overflow-wrap: anywhere; }
.okc { color: var(--ok); }
.badc { color: var(--bad); }
.addrow { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; padding: 10px 14px; }
</style>
