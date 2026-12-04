<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { checkSignInProvider, saveSignInProvider, type SignInCheck, type SignInProvider, type SignInProviders } from '../api/signInProviders';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import SwitchControl from './SwitchControl.vue';
import { failText } from './failText';

// GOOGLE1: one provider's block (Google or the generic OpenID Connect one). One Save sends the whole block with the version of the read (a stale one:
// 409). The client secret is write-only: this page shows "set" or "not set" and a field to replace it. A changed client id or authority does not
// carry the saved secret along (it has to be entered again or removed), like the mail password. Nothing saved and switched off: the server's own
// Authentication:* configuration is used, and the block says so.
const props = defineProps<{ provider: SignInProvider; version: string }>();
const emit = defineEmits<{ saved: [providers: SignInProviders] }>();
const { t, locale } = useI18n();

const isOidc = computed(() => props.provider.id === 'oidc');
const draftOf = (p: SignInProvider) => ({
  enabled: p.enabled,
  clientId: p.clientId ?? '',
  authority: p.authority ?? '',
  displayName: p.displayName ?? '',
});
const form = ref(draftOf(props.provider));
const replacing = ref(false);
const newSecret = ref('');
const clearing = ref(false);
const saving = ref(false);
const message = ref('');
const bad = ref(false);
const checking = ref(false);
const check = ref<SignInCheck | null>(null);
const copied = ref(false);

const dirty = computed(() => JSON.stringify(form.value) !== JSON.stringify(draftOf(props.provider)) || newSecret.value !== '' || clearing.value);
const routeChanged = computed(() => {
  const was = draftOf(props.provider);
  return props.provider.secretSet && (form.value.clientId !== was.clientId || form.value.authority !== was.authority);
});
const secretNeeded = computed(() => routeChanged.value && newSecret.value === '' && !clearing.value);
const secretShown = computed(() => props.provider.secretSet && !clearing.value);
const setOn = computed(() => (props.provider.secretSetOn ? formatDateTime(props.provider.secretSetOn, locale.value as Locale) : ''));
const sourceText = computed(() => {
  const p = props.provider;
  if (p.source === 'Settings') return p.active ? t('admin.signin.sourceSettings') : t('admin.signin.sourceSettingsOff');
  return p.source === 'Configuration' ? t('admin.signin.sourceConfiguration') : t('admin.signin.sourceNone');
});

const fieldErrors: Readonly<Record<string, string>> = {
  'Auth.ProviderClientId': 'admin.signin.error.clientId',
  'Auth.ProviderClientSecret': 'admin.signin.error.clientSecret',
  'Auth.ProviderSecretBoth': 'admin.signin.error.secretBoth',
  'Auth.ProviderSecretRequired': 'admin.signin.error.secretRequired',
  'Auth.ProviderAuthority': 'admin.signin.error.authority',
  'Auth.ProviderDisplayName': 'admin.signin.error.displayName',
  'Auth.ProviderIncomplete': 'admin.signin.error.incomplete',
  'Auth.ProviderNotConfigured': 'admin.signin.error.notConfigured',
  'Conflict.Concurrency': 'error.Conflict.Concurrency',
};
const checkTexts: Readonly<Record<string, string>> = {
  Ok: 'admin.signin.check.Ok',
  HttpStatus: 'admin.signin.check.HttpStatus',
  MetadataInvalid: 'admin.signin.check.MetadataInvalid',
  CertificateNotTrusted: 'admin.signin.check.CertificateNotTrusted',
  Unreachable: 'admin.signin.check.Unreachable',
  Timeout: 'admin.signin.check.Timeout',
};

const checkText = computed(() => {
  const key = check.value ? checkTexts[check.value.code] : undefined;
  return key ? t(key) : (check.value?.message ?? '');
});

const blank = (text: string) => text.trim() || null;

async function save() {
  message.value = '';
  if (secretNeeded.value) {
    bad.value = true;
    message.value = t('admin.signin.error.secretRequired');
    return;
  }

  saving.value = true;
  const f = form.value;
  const result = await saveSignInProvider(props.provider.id, {
    version: props.version,
    enabled: f.enabled,
    clientId: blank(f.clientId),
    ...(isOidc.value ? { authority: blank(f.authority), displayName: blank(f.displayName) } : {}),
    clientSecret: newSecret.value === '' ? null : newSecret.value,
    clearSecret: clearing.value,
  });
  saving.value = false;
  bad.value = !result.ok;
  if (!result.ok) {
    const key = fieldErrors[result.code ?? ''];
    message.value = key ? t(key) : failText(t, result);
    return;
  }

  newSecret.value = '';
  replacing.value = false;
  clearing.value = false;
  check.value = null;
  message.value = t('shell.settings.saved');
  emit('saved', result.data);
}

function cancel() {
  form.value = draftOf(props.provider);
  newSecret.value = '';
  replacing.value = false;
  clearing.value = false;
  message.value = '';
}

async function runCheck() {
  checking.value = true;
  check.value = null;
  message.value = '';
  const result = await checkSignInProvider(props.provider.id);
  checking.value = false;
  if (result.ok) {
    check.value = result.data;
    return;
  }

  bad.value = true;
  const key = fieldErrors[result.code ?? ''];
  message.value = key ? t(key) : failText(t, result);
}

async function copy() {
  try {
    await navigator.clipboard.writeText(props.provider.redirectUri);
    copied.value = true;
    window.setTimeout(() => { copied.value = false; }, 2500);
  } catch {
    copied.value = false;
  }
}

// A save of the other block replaces this one's data too: only a clean form follows it.
watch(() => props.provider, (provider) => {
  if (!dirty.value) form.value = draftOf(provider);
});
</script>

<template>
  <form class="gcard sys" :data-testid="`signin-${provider.id}`" @submit.prevent>
    <div class="sset">
      <h3>{{ isOidc ? t('admin.signin.oidc.title') : t('admin.signin.google.title') }}</h3>
      <p class="hint">{{ isOidc ? t('admin.signin.oidc.help') : t('admin.signin.google.help') }}</p>
      <p v-if="isOidc" class="hint">{{ t('admin.signin.oidc.trust') }}</p>
      <p class="hint" :data-testid="`signin-${provider.id}-source`">{{ sourceText }}</p>
      <div class="srow">
        <div class="slab"><b>{{ t('admin.signin.enabled') }}</b><small>{{ t('admin.signin.enabledHint') }}</small></div>
        <div class="ctl"><SwitchControl v-model="form.enabled" :label="t('admin.signin.enabled')" :testid="`signin-${provider.id}-enabled`" /></div>
      </div>
      <div v-if="isOidc" class="srow">
        <div class="slab"><b>{{ t('admin.signin.authority') }}</b><small>{{ t('admin.signin.authorityHint') }}</small></div>
        <div class="ctl"><input v-model="form.authority" class="wide" maxlength="500" :aria-label="t('admin.signin.authority')" :data-testid="`signin-${provider.id}-authority`"></div>
      </div>
      <div v-if="isOidc" class="srow">
        <div class="slab"><b>{{ t('admin.signin.displayName') }}</b><small>{{ t('admin.signin.displayNameHint') }}</small></div>
        <div class="ctl"><input v-model="form.displayName" maxlength="50" placeholder="SSO" :aria-label="t('admin.signin.displayName')" :data-testid="`signin-${provider.id}-name`"></div>
      </div>
      <div class="srow">
        <div class="slab"><b>{{ t('admin.signin.clientId') }}</b></div>
        <div class="ctl"><input v-model="form.clientId" class="wide" maxlength="200" autocomplete="off" :aria-label="t('admin.signin.clientId')" :data-testid="`signin-${provider.id}-client-id`"></div>
      </div>
      <div class="srow">
        <div class="slab"><b>{{ t('admin.signin.secret') }}</b><small>{{ t('admin.signin.secretHint') }}</small></div>
        <div class="ctl signin">
          <span class="pw">
            <template v-if="secretShown && !replacing && !routeChanged">
              <span :data-testid="`signin-${provider.id}-secret-state`">●●●●●● {{ provider.secretUnreadable ? t('admin.signin.secretLost') : t('admin.signin.secretSet', { when: setOn }) }}</span>
              <button type="button" class="abtn sm" :data-testid="`signin-${provider.id}-secret-replace`" @click="replacing = true">{{ t('admin.signin.replace') }}</button>
              <button type="button" class="abtn sm" :data-testid="`signin-${provider.id}-secret-clear`" @click="clearing = true">{{ t('admin.signin.remove') }}</button>
            </template>
            <template v-else>
              <span v-if="clearing" :data-testid="`signin-${provider.id}-secret-state`">{{ t('admin.signin.secretRemoving') }}</span>
              <span v-else-if="!provider.secretSet" :data-testid="`signin-${provider.id}-secret-state`">{{ t('admin.signin.secretNotSet') }}</span>
              <input
                v-if="!clearing" v-model="newSecret" type="password" maxlength="500" autocomplete="new-password"
                :placeholder="t('admin.signin.secretNew')" :aria-label="t('admin.signin.secretNew')" :data-testid="`signin-${provider.id}-secret`"
              >
              <button v-if="clearing" type="button" class="abtn sm" @click="clearing = false">{{ t('admin.signin.keep') }}</button>
            </template>
          </span>
        </div>
      </div>
      <div class="srow">
        <div class="slab"><b>{{ t('admin.signin.redirect') }}</b><small>{{ t('admin.signin.redirectHint') }}</small></div>
        <div class="ctl">
          <input class="wide" :value="provider.redirectUri" readonly :aria-label="t('admin.signin.redirect')" :data-testid="`signin-${provider.id}-redirect`">
          <button type="button" class="abtn sm" :data-testid="`signin-${provider.id}-copy`" @click="copy">{{ copied ? t('admin.signin.copied') : t('admin.signin.copy') }}</button>
        </div>
      </div>
      <div class="srow">
        <div class="slab"><b>{{ t('admin.signin.check.title') }}</b><small>{{ t('admin.signin.check.hint') }}</small></div>
        <div class="ctl">
          <button type="button" class="abtn sm" :disabled="checking" :data-testid="`signin-${provider.id}-check`" @click="runCheck">{{ t('admin.signin.check.run') }}</button>
        </div>
      </div>
      <p v-if="check" class="out" :class="{ bad: !check.ok }" role="status" :data-testid="`signin-${provider.id}-check-result`">{{ checkText }}</p>
      <div class="actions">
        <span v-if="message" class="out" :class="{ bad }" role="status" :data-testid="`signin-${provider.id}-message`">{{ message }}</span>
        <button type="button" class="abtn" :disabled="!dirty || saving" :data-testid="`signin-${provider.id}-cancel`" @click="cancel">{{ t('common.cancel') }}</button>
        <button type="button" class="abtn primary" :disabled="!dirty || saving" :data-testid="`signin-${provider.id}-save`" @click="save">{{ t('common.save') }}</button>
      </div>
    </div>
  </form>
</template>

<style scoped>
.sset { padding: 6px 0 4px; }
.sset h3 { margin: 10px 18px 2px; font-size: 12px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); }
.hint { margin: 4px 18px 8px; color: var(--text-3); font-size: 12.5px; line-height: 1.45; }
.srow { display: flex; align-items: center; gap: 24px; padding: 11px 18px; border-bottom: 1px solid var(--line); }
.srow .slab { flex: 1; min-width: 0; }
.srow .slab b { display: block; font-weight: 600; }
.srow .slab small { display: block; color: var(--text-3); font-size: 12.5px; margin-top: 2px; line-height: 1.45; }
.srow .ctl { flex: none; display: flex; align-items: center; gap: 6px; color: var(--text-2); font-size: 13px; max-width: 60%; }
.srow .ctl input:not([type=checkbox]) { border: 1px solid var(--line); border-radius: 6px; padding: 6px 9px; background: var(--surface-2); color: var(--text); font: inherit; font-size: 13px; min-width: 0; }
.srow .ctl input.wide { width: 320px; max-width: 100%; }
.signin { flex-wrap: wrap; justify-content: flex-end; }
.pw { display: inline-flex; align-items: center; gap: 8px; flex-wrap: wrap; max-width: 100%; }
.pw input { min-width: 0; max-width: 100%; }
.actions { display: flex; align-items: center; justify-content: flex-end; gap: 8px; padding: 10px 18px 6px; }
.out { margin: 0 auto 0 0; padding: 0 18px 6px; color: var(--text-2); font-size: 13px; }
.actions .out { padding: 0; }
.out.bad { color: var(--bad); }
</style>
