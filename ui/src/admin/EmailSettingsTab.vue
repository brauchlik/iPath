<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { saveMailSettings, type MailSecurity, type MailSettings } from '../api/mail';
import StickySaveBar from '../components/StickySaveBar.vue';
import { failText } from './failText';

// Mockup 19, Settings tab, "Outgoing mail": sender, reply-to, server, sign-in. One Save sends the whole form with the version of the read
// (a stale one: 409, and the page says so). The password is write-only: this page never receives it, shows "set" or "not set" (and since
// when) and a field to replace it. Blank host, sender and user: the server uses its own configuration. Incoming mailboxes, the bounce
// address and the retry count of the mockup are not built (E1 report).
const props = defineProps<{ settings: MailSettings }>();
const emit = defineEmits<{ saved: [settings: MailSettings] }>();
const { t, locale } = useI18n();

const draftOf = (s: MailSettings) => ({
  fromName: s.fromName ?? '',
  fromAddress: s.fromAddress ?? '',
  replyTo: s.replyTo ?? '',
  host: s.host ?? '',
  port: s.port === null ? '' : String(s.port),
  security: (s.security ?? 'Auto') as MailSecurity,
  userName: s.userName ?? '',
});
const form = ref(draftOf(props.settings));
const replacing = ref(false);
const newPassword = ref('');
const clearing = ref(false);
const saving = ref(false);
const message = ref('');
const bad = ref(false);

const dirty = computed(() => JSON.stringify(form.value) !== JSON.stringify(draftOf(props.settings)) || newPassword.value !== '' || clearing.value);
// M1: a changed server, port, security or user name does not carry the stored password along: it has to be entered again (or removed).
const routeChanged = computed(() => {
  const was = draftOf(props.settings);
  const f = form.value;
  return props.settings.passwordSet && (f.host !== was.host || f.port !== was.port || f.security !== was.security || f.userName !== was.userName);
});
const passwordNeeded = computed(() => routeChanged.value && newPassword.value === '' && !clearing.value);
const passwordShown = computed(() => props.settings.passwordSet && !clearing.value);
const setOn = computed(() => (props.settings.passwordSetOn ? formatDateTime(props.settings.passwordSetOn, locale.value as Locale) : ''));

const fieldErrors: Readonly<Record<string, string>> = {
  'Mail.Host': 'admin.email.error.host',
  'Mail.Port': 'admin.email.error.port',
  'Mail.Security': 'admin.email.error.security',
  'Mail.FromAddress': 'admin.email.error.from',
  'Mail.ReplyTo': 'admin.email.error.replyTo',
  'Mail.UserName': 'admin.email.error.userName',
  'Mail.FromName': 'admin.email.error.fromName',
  'Mail.Password': 'admin.email.error.password',
  'Mail.PasswordRequired': 'admin.email.error.passwordRequired',
  'Mail.SecurityNone': 'admin.email.error.securityNone',
  'Conflict.Concurrency': 'error.Conflict.Concurrency',
};

const blank = (text: string) => text.trim() || null;

async function save() {
  message.value = '';
  if (passwordNeeded.value) {
    bad.value = true;
    message.value = t('admin.email.error.passwordRequired');
    return;
  }

  saving.value = true;
  const f = form.value;
  const host = blank(f.host);
  const result = await saveMailSettings({
    version: props.settings.version,
    host,
    port: host ? Number(f.port) : null,
    security: host ? f.security : null,
    userName: blank(f.userName),
    fromAddress: blank(f.fromAddress),
    fromName: blank(f.fromName),
    replyTo: blank(f.replyTo),
    password: newPassword.value === '' ? null : newPassword.value,
    clearPassword: clearing.value,
  });
  saving.value = false;
  bad.value = !result.ok;
  if (!result.ok) {
    const key = fieldErrors[result.code ?? ''];
    message.value = key ? t(key) : failText(t, result);
    return;
  }

  newPassword.value = '';
  replacing.value = false;
  clearing.value = false;
  message.value = t('shell.settings.saved');
  emit('saved', result.data);
}

function cancel() {
  form.value = draftOf(props.settings);
  newPassword.value = '';
  replacing.value = false;
  clearing.value = false;
  message.value = '';
}

watch(() => props.settings, (settings) => {
  form.value = draftOf(settings);
});
</script>

<template>
  <form class="gcard sys" data-testid="mail-settings" @submit.prevent>
    <div class="sset">
      <h3>{{ t('admin.email.settings.outgoing') }}</h3>
      <p class="hint" data-testid="mail-settings-source">{{ settings.source === 'Settings' ? t('admin.email.settings.usingSettings') : settings.source === 'Configuration' ? t('admin.email.settings.usingConfiguration') : t('admin.email.settings.usingNothing') }}</p>
      <div class="srow" data-setting="sender">
        <div class="slab"><b>{{ t('admin.email.settings.sender') }}</b><small>{{ t('admin.email.settings.senderHint') }}</small></div>
        <div class="ctl">
          <input v-model="form.fromName" maxlength="100" :placeholder="t('admin.email.settings.fromName')" :aria-label="t('admin.email.settings.fromName')" data-testid="mail-from-name">
          <input v-model="form.fromAddress" class="wide" type="email" maxlength="200" :placeholder="t('admin.email.settings.fromAddress')" :aria-label="t('admin.email.settings.fromAddress')" data-testid="mail-from-address">
        </div>
      </div>
      <div class="srow" data-setting="replyTo">
        <div class="slab"><b>{{ t('admin.email.settings.replyTo') }}</b><small>{{ t('admin.email.settings.replyToHint') }}</small></div>
        <div class="ctl"><input v-model="form.replyTo" class="wide" type="email" maxlength="200" :aria-label="t('admin.email.settings.replyTo')" data-testid="mail-reply-to"></div>
      </div>
      <div class="srow" data-setting="server">
        <div class="slab"><b>{{ t('admin.email.settings.server') }}</b><small>{{ t('admin.email.settings.serverHint') }}</small></div>
        <div class="ctl">
          <input v-model="form.host" class="wide" maxlength="255" :aria-label="t('admin.email.settings.host')" data-testid="mail-host">
          :
          <input v-model="form.port" type="number" min="1" max="65535" :aria-label="t('admin.email.settings.port')" data-testid="mail-port">
          <select v-model="form.security" :aria-label="t('admin.email.settings.securityLabel')" data-testid="mail-security">
            <option value="Auto">{{ t('admin.email.settings.securityAuto') }}</option>
            <option value="StartTls">STARTTLS</option>
            <option value="Tls">TLS</option>
            <option value="None">{{ t('admin.email.settings.securityNone') }}</option>
          </select>
        </div>
      </div>
      <div class="srow" data-setting="signIn">
        <div class="slab"><b>{{ t('admin.email.settings.signIn') }}</b><small>{{ t('admin.email.settings.signInHint') }}</small></div>
        <div class="ctl signin">
          <input v-model="form.userName" maxlength="200" :placeholder="t('admin.email.settings.userName')" :aria-label="t('admin.email.settings.userName')" autocomplete="off" data-testid="mail-user">
          <span class="pw">
            <template v-if="passwordShown && !replacing && !routeChanged">
              <span data-testid="mail-password-state">●●●●●● {{ settings.passwordUnreadable ? t('admin.email.settings.passwordLost') : t('admin.email.settings.passwordSet', { when: setOn }) }}</span>
              <button type="button" class="abtn sm" data-testid="mail-password-replace" @click="replacing = true">{{ t('admin.email.settings.replace') }}</button>
              <button type="button" class="abtn sm" data-testid="mail-password-clear" @click="clearing = true">{{ t('admin.email.settings.remove') }}</button>
            </template>
            <template v-else>
              <span v-if="clearing" data-testid="mail-password-state">{{ t('admin.email.settings.passwordRemoving') }}</span>
              <span v-else-if="!settings.passwordSet" data-testid="mail-password-state">{{ t('admin.email.settings.passwordNotSet') }}</span>
              <input
                v-if="!clearing" v-model="newPassword" type="password" maxlength="500" autocomplete="new-password"
                :placeholder="t('admin.email.settings.passwordNew')" :aria-label="t('admin.email.settings.passwordNew')" data-testid="mail-password"
              >
              <button v-if="clearing" type="button" class="abtn sm" data-testid="mail-password-keep" @click="clearing = false">{{ t('admin.email.settings.keep') }}</button>
            </template>
          </span>
        </div>
      </div>
      <p class="hint">{{ t('admin.email.settings.passwordHint') }}</p>
    </div>
    <StickySaveBar
      :dirty="dirty" :saving="saving" :message="message" :failed="bad" save-testid="mail-settings-save" cancel-testid="mail-settings-cancel"
      message-testid="mail-settings-message" @save="save" @cancel="cancel"
    />
  </form>
</template>

<style scoped>
.sset { padding: 6px 0 4px; }
.sset h3 { margin: 10px 18px 2px; font-size: 12px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); }
.hint { margin: 4px 18px 8px; color: var(--text-3); font-size: 12.5px; line-height: 1.45; }
.srow { display: flex; align-items: center; gap: 24px; padding: 11px 18px; border-bottom: 1px solid var(--line); }
.sset .srow:last-of-type { border-bottom: 0; }
.srow .slab { flex: 1; min-width: 0; }
.srow .slab b { display: block; font-weight: 600; }
.srow .slab small { display: block; color: var(--text-3); font-size: 12.5px; margin-top: 2px; line-height: 1.45; }
.srow .ctl { flex: none; display: flex; align-items: center; gap: 6px; color: var(--text-2); font-size: 13px; }
.srow .ctl input:not([type=checkbox]), .srow .ctl select { border: 1px solid var(--line); border-radius: 6px; padding: 6px 9px; background: var(--surface-2); color: var(--text); font: inherit; font-size: 13px; }
.srow .ctl input[type=number] { width: 80px; }
.srow .ctl input.wide { width: 240px; }
.signin { flex-wrap: wrap; justify-content: flex-end; }
.pw { display: inline-flex; align-items: center; gap: 8px; }
</style>
