<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { saveMailbox, type EmailImportSettings, type MailboxAfterImport, type MailboxSecurity } from '../api/emailImport';
import StickySaveBar from '../components/StickySaveBar.vue';
import SwitchControl from './SwitchControl.vue';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { isStale, problemText } from './emailImportText';

// EMAILIN1: one mailbox, new or existing. The password is write-only: typed text replaces, nothing keeps the stored one; a changed server, port,
// security or user name does not carry it along (it has to be entered again), like the outgoing mail. The editor opens only after the 2FA check
// (the tab asks first); a late 403 shows the code dialog and repeats the save with the typed values still here. The server decides every call.
const props = defineProps<{ settings: EmailImportSettings; mailboxId: string | null }>();
const emit = defineEmits<{ settings: [settings: EmailImportSettings]; done: []; cancel: []; reload: [] }>();
const { t, locale } = useI18n();

const existing = computed(() => props.settings.mailboxes.find((m) => m.id === props.mailboxId) ?? null);
const id = ref(props.mailboxId ?? '');
const m = existing.value;
const form = ref({
  name: m?.name ?? '',
  host: m?.host ?? '',
  port: String(m?.port ?? 993),
  security: (m?.security ?? 'Tls') as MailboxSecurity,
  userName: m?.userName ?? '',
  folder: m?.folder ?? 'INBOX',
  quarantineFolder: m?.quarantineFolder ?? '',
  afterImport: (m?.afterImport ?? 'Delete') as MailboxAfterImport,
  processedFolder: m?.processedFolder ?? '',
  defaultGroupId: m?.defaultGroupId ?? '',
  lookBackDays: String(m?.lookBackDays ?? 10),
  publishDirectly: m?.publishDirectly ?? true,
  requireSenderCheck: m?.requireSenderCheck ?? true,
  maxAttachmentMb: String(m?.maxAttachmentMb ?? 50),
  maxAttachments: String(m?.maxAttachments ?? 20),
  enabled: m?.enabled ?? true,
});
const replacing = ref(false);
const password = ref('');
const saving = ref(false);
const message = ref('');
const bad = ref(false);
const stale = ref(false);

const isNew = computed(() => props.mailboxId === null);
const idOk = computed(() => /^[a-z0-9]([a-z0-9-]*[a-z0-9])?$/.test(id.value) && id.value.length <= 40);
const passwordInput = computed(() => replacing.value || !existing.value?.passwordSet || existing.value.passwordUnreadable);
const setOn = computed(() => (existing.value?.passwordSetOn ? formatDateTime(existing.value.passwordSetOn, locale.value as Locale) : ''));
const routeChanged = computed(() => {
  const was = existing.value;
  const f = form.value;
  return !!was?.passwordSet && (f.host.trim() !== was.host || Number(f.port) !== was.port || f.security !== was.security || f.userName.trim() !== was.userName);
});
const groupLabel = (g: { name: string; community: string }) => `${g.community} › ${g.name}`;

const blank = (text: string) => text.trim() || null;
const whole = (text: string) => (/^\d+$/.test(text.trim()) ? Number(text.trim()) : null);

function fail(text: string, isStaleAnswer = false) {
  bad.value = true;
  stale.value = isStaleAnswer;
  message.value = text;
}

async function save() {
  message.value = '';
  bad.value = false;
  stale.value = false;
  if (isNew.value && !idOk.value) return fail(t('admin.mailimport.error.id'));
  if (isNew.value && props.settings.mailboxes.some((x) => x.id === id.value)) return fail(t('admin.mailimport.error.idTaken'));
  if (routeChanged.value && password.value === '') return fail(t('admin.mailimport.error.passwordRequired'));
  if ((isNew.value || !existing.value?.passwordSet) && password.value === '' && form.value.enabled) return fail(t('admin.mailimport.error.passwordRequired'));

  saving.value = true;
  const f = form.value;
  const answer = await saveMailbox(id.value, {
    version: props.settings.version,
    name: f.name,
    host: f.host,
    port: whole(f.port),
    security: f.security,
    userName: f.userName,
    folder: blank(f.folder),
    quarantineFolder: blank(f.quarantineFolder),
    afterImport: f.afterImport,
    processedFolder: blank(f.processedFolder),
    defaultGroupId: f.defaultGroupId === '' ? null : f.defaultGroupId,
    lookBackDays: whole(f.lookBackDays),
    publishDirectly: f.publishDirectly,
    requireSenderCheck: f.requireSenderCheck,
    maxAttachmentMb: whole(f.maxAttachmentMb),
    maxAttachments: whole(f.maxAttachments),
    enabled: f.enabled,
    password: password.value === '' ? null : password.value,
    clearPassword: false,
  });
  saving.value = false;
  if (!answer.ok) return fail(problemText(t, answer), isStale(answer));
  password.value = '';
  emit('settings', answer.data);
  emit('done');
}
</script>

<template>
  <form class="editor" data-testid="mailimport-editor" @submit.prevent>
    <h3>{{ isNew ? t('admin.mailimport.editorNew') : t('admin.mailimport.editorEdit', { id }) }}</h3>

    <div class="field">
      <div class="lbl"><label for="mi-id">{{ t('admin.mailimport.idLabel') }}</label><span class="hint">{{ t('admin.mailimport.idHint') }}</span></div>
      <input id="mi-id" v-model="id" class="inp" maxlength="40" autocomplete="off" :readonly="!isNew" data-testid="mailimport-id">
    </div>
    <div class="field">
      <div class="lbl"><label for="mi-name">{{ t('admin.mailimport.nameLabel') }}</label></div>
      <input id="mi-name" v-model="form.name" class="inp" maxlength="100" autocomplete="off" data-testid="mailimport-name">
    </div>
    <div class="field">
      <div class="lbl"><label for="mi-host">{{ t('admin.mailimport.hostLabel') }}</label><span class="hint">{{ t('admin.mailimport.hostHint') }}</span></div>
      <input id="mi-host" v-model="form.host" class="inp" maxlength="255" autocomplete="off" placeholder="imap.example.org" data-testid="mailimport-host">
    </div>
    <div class="field two">
      <div>
        <div class="lbl"><label for="mi-port">{{ t('admin.mailimport.portLabel') }}</label></div>
        <input id="mi-port" v-model="form.port" class="inp short" autocomplete="off" inputmode="numeric" data-testid="mailimport-port">
      </div>
      <div>
        <div class="lbl"><label for="mi-security">{{ t('admin.mailimport.securityLabel') }}</label></div>
        <select id="mi-security" v-model="form.security" class="inp sel" data-testid="mailimport-security">
          <option value="Tls">{{ t('admin.mailimport.security.Tls') }}</option>
          <option value="StartTls">{{ t('admin.mailimport.security.StartTls') }}</option>
          <option value="Auto">{{ t('admin.mailimport.security.Auto') }}</option>
        </select>
      </div>
    </div>
    <div class="field">
      <div class="lbl"><label for="mi-account">{{ t('admin.mailimport.userLabel') }}</label></div>
      <input id="mi-account" v-model="form.userName" class="inp" maxlength="200" autocomplete="off" data-testid="mailimport-user">
    </div>
    <div class="field">
      <div class="lbl"><label for="mi-secret">{{ t('admin.mailimport.passwordLabel') }}</label><span class="hint">{{ t('admin.mailimport.passwordHint') }}</span></div>
      <p v-if="existing?.passwordUnreadable" class="note bad" role="alert" data-testid="mailimport-password-lost">{{ t('admin.mailimport.passwordUnreadable') }}</p>
      <p v-else-if="existing?.passwordSet && !replacing" class="state" data-testid="mailimport-password-state">
        ●●●●●● {{ t('admin.mailimport.passwordSet', { when: setOn }) }}
        <button type="button" class="sbtn" data-testid="mailimport-password-replace" @click="replacing = true">{{ t('admin.mailimport.passwordReplace') }}</button>
      </p>
      <template v-if="passwordInput">
        <input id="mi-secret" v-model="password" type="password" class="inp" maxlength="500" autocomplete="new-password" data-testid="mailimport-password">
        <button v-if="replacing && !existing?.passwordUnreadable && !routeChanged" type="button" class="sbtn" @click="replacing = false; password = ''">{{ t('admin.mailimport.passwordKeep') }}</button>
      </template>
    </div>

    <div class="field">
      <div class="lbl"><label for="mi-group">{{ t('admin.mailimport.groupLabel') }}</label><span class="hint">{{ t('admin.mailimport.groupHint') }}</span></div>
      <select id="mi-group" v-model="form.defaultGroupId" class="inp sel" data-testid="mailimport-group">
        <option value="" disabled>{{ t('admin.mailimport.groupChoose') }}</option>
        <option v-for="g in settings.groups" :key="g.id" :value="g.id">{{ groupLabel(g) }}</option>
      </select>
    </div>
    <label class="cm"><SwitchControl v-model="form.publishDirectly" :label="t('admin.mailimport.publishLabel')" testid="mailimport-publish" /><span>{{ t('admin.mailimport.publishLabel') }}</span></label>
    <p class="hintline">{{ t('admin.mailimport.publishHint') }}</p>
    <label class="cm"><SwitchControl v-model="form.requireSenderCheck" :label="t('admin.mailimport.checkLabel')" testid="mailimport-check" /><span>{{ t('admin.mailimport.checkLabel') }}</span></label>
    <p class="hintline">{{ t('admin.mailimport.checkHint') }}</p>

    <div class="field two">
      <div>
        <div class="lbl"><label for="mi-folder">{{ t('admin.mailimport.folderLabel') }}</label></div>
        <input id="mi-folder" v-model="form.folder" class="inp" maxlength="200" data-testid="mailimport-folder">
      </div>
      <div>
        <div class="lbl"><label for="mi-quarantine">{{ t('admin.mailimport.quarantineLabel') }}</label></div>
        <input id="mi-quarantine" v-model="form.quarantineFolder" class="inp" maxlength="200" data-testid="mailimport-quarantine">
      </div>
    </div>
    <p class="hintline">{{ t('admin.mailimport.quarantineHint') }}</p>
    <div class="field two">
      <div>
        <div class="lbl"><label for="mi-after">{{ t('admin.mailimport.afterLabel') }}</label></div>
        <select id="mi-after" v-model="form.afterImport" class="inp sel" data-testid="mailimport-after">
          <option value="Delete">{{ t('admin.mailimport.after.Delete') }}</option>
          <option value="Move">{{ t('admin.mailimport.after.Move') }}</option>
        </select>
      </div>
      <div v-if="form.afterImport === 'Move'">
        <div class="lbl"><label for="mi-processed">{{ t('admin.mailimport.processedLabel') }}</label></div>
        <input id="mi-processed" v-model="form.processedFolder" class="inp" maxlength="200" data-testid="mailimport-processed">
      </div>
    </div>
    <div class="field two">
      <div>
        <div class="lbl"><label for="mi-lookback">{{ t('admin.mailimport.lookBackLabel') }}</label></div>
        <input id="mi-lookback" v-model="form.lookBackDays" class="inp short" inputmode="numeric" data-testid="mailimport-lookback">
      </div>
      <div>
        <div class="lbl"><label for="mi-maxmb">{{ t('admin.mailimport.maxMbLabel') }}</label></div>
        <input id="mi-maxmb" v-model="form.maxAttachmentMb" class="inp short" inputmode="numeric" data-testid="mailimport-maxmb">
      </div>
      <div>
        <div class="lbl"><label for="mi-maxfiles">{{ t('admin.mailimport.maxFilesLabel') }}</label></div>
        <input id="mi-maxfiles" v-model="form.maxAttachments" class="inp short" inputmode="numeric" data-testid="mailimport-maxfiles">
      </div>
    </div>
    <label class="cm"><SwitchControl v-model="form.enabled" :label="t('admin.mailimport.enabledLabel')" testid="mailimport-enabled" /><span>{{ t('admin.mailimport.enabledLabel') }}</span></label>

    <p v-if="stale" class="hintline"><button type="button" class="sbtn" data-testid="mailimport-reload" @click="emit('reload')">{{ t('admin.mailimport.reload') }}</button></p>
    <StickySaveBar
      :dirty="true" always :saving="saving" :message="message" :failed="bad" save-testid="mailimport-save" cancel-testid="mailimport-cancel"
      message-testid="mailimport-message" @save="save" @cancel="emit('cancel')"
    />
  </form>
</template>

<style scoped>
.editor { padding: 6px 18px 12px; border-top: 1px solid var(--line); min-width: 0; }
.editor h3 { margin: 10px 0 8px; font-size: 12px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); }
.editor .inp { max-width: 100%; }
.short { width: 110px; }
.sel { width: auto; min-width: 0; }
.two { display: flex; flex-wrap: wrap; gap: 8px 24px; }
.state { margin: 0 0 6px; display: flex; flex-wrap: wrap; align-items: center; gap: 8px; font-size: 13px; color: var(--text-2); }
.cm { display: flex; align-items: center; gap: 10px; padding: 2px 0; overflow-wrap: anywhere; }
.hintline { margin: 2px 0 10px 46px; color: var(--text-3); font-size: 12.5px; line-height: 1.45; }
</style>
