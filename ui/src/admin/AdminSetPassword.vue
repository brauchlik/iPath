<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import { brokenRules } from '../account/passwordRules';
import { usePasswordRules } from '../account/usePasswordRules';
import { ensureTwoFactor } from '../account/stepUp';
import { setUserPassword } from '../api/admin';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import PasswordField from '../components/PasswordField.vue';

// R32: a system admin types a new password for another account. Shown only for a target who is no system admin (the server refuses
// those too). The password lives in this component only and is cleared after every attempt, successful or not.
const props = defineProps<{ userId: string; name: string; target: { roles: readonly string[] } }>();
const emit = defineEmits<{ result: [ok: boolean, text: string] }>();
const { t } = useI18n();
const { rules } = usePasswordRules();
const open = ref(false);
const password = ref('');
const repeat = ref('');
const error = ref('');
const confirming = ref(false);
const busy = ref(false);
const available = computed(() => !props.target.roles.includes('Admin'));

function clear() {
  password.value = '';
  repeat.value = '';
}

// ADMIN2FA2: setting a password is a sensitive function; the 2FA check is made here, before anything is typed.
async function openForm() {
  if (await ensureTwoFactor()) open.value = true;
}

function close() {
  clear();
  error.value = '';
  open.value = false;
}

function ask() {
  error.value = !password.value
    ? t('error.Account.PasswordRequired')
    : rules.value && brokenRules(rules.value, password.value).length > 0
      ? t('error.Account.WeakPassword')
      : password.value !== repeat.value ? t('admin.user.setPw.mismatch') : '';
  confirming.value = error.value === '';
}

async function save() {
  confirming.value = false;
  busy.value = true;
  const result = await setUserPassword(props.userId, password.value);
  busy.value = false;
  clear();
  if (result.ok) {
    error.value = '';
    open.value = false;
    emit('result', true, t('admin.user.setPw.done'));
    return;
  }

  error.value = t(errorMessageKey(result));
}
</script>

<template>
  <!-- ADMUSER1: the row of account actions is one line; the default slot holds the page's other buttons, "Set password" ends the row and the form opens below it. -->
  <div class="setpw" :data-testid="available ? 'set-password' : undefined">
    <div class="acts acts1"><slot /><button v-if="available && !open" type="button" class="abtn adm" data-testid="set-password-open" @click="openForm">{{ t('admin.user.setPw.open') }}</button></div>
    <template v-if="available">
      <form v-if="open" novalidate @submit.prevent="ask">
        <h3>{{ t('admin.user.setPw.open') }}</h3>
        <p class="sub">{{ t('admin.user.setPw.hint') }}</p>
        <PasswordField id="sp-password" v-model="password" :label="t('admin.user.setPw.new')" autocomplete="new-password" :rules="rules" />
        <PasswordField id="sp-repeat" v-model="repeat" :label="t('admin.user.setPw.repeat')" autocomplete="new-password" />
        <p v-if="error" class="err" role="alert" data-testid="set-password-error">{{ error }}</p>
        <div class="acts">
          <button type="submit" class="abtn primary" :disabled="busy" data-testid="set-password-submit">{{ t('admin.user.setPw.submit') }}</button>
          <button type="button" class="abtn" data-testid="set-password-cancel" @click="close">{{ t('common.cancel') }}</button>
        </div>
      </form>
      <ConfirmDialog
        v-if="confirming" :title="t('admin.user.setPw.open')" :message="t('admin.user.setPw.confirm', { name })"
        :confirm-label="t('admin.user.setPw.submit')" @confirm="save" @cancel="confirming = false"
      />
    </template>
  </div>
</template>
