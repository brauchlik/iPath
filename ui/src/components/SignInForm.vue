<script setup lang="ts">
import { nextTick, onMounted, reactive, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { login, resendConfirmation } from '../api/account';
import type { ExternalProvider } from '../api/account';
import { errorMessageKey } from '../account/errorMessages';
import { legacyStepFrom, startLegacyStep, takeSignInNotice } from '../account/legacyStep';
import { useRegistration } from '../account/useRegistration';
import { useSession } from '../session/useSession';
import NoticeBox from './NoticeBox.vue';
import PasswordField from './PasswordField.vue';
import TextField from './TextField.vue';

// landing: a part of the landing page, whose headline is the page's h1; elsewhere the form is the page.
// providers: the external sign-ins to offer above the form (an empty list offers none).
defineProps<{ landing?: boolean; providers?: ExternalProvider[] }>();
const { t } = useI18n();
const router = useRouter();
const route = useRoute();
const session = useSession();
const { page } = useRegistration();

// Email or user name: the server matches the email first, then the user name.
const email = ref('');
const password = ref('');
const remember = defineModel<boolean>('remember', { default: false });
const busy = ref(false);
const fieldErrors = reactive({ email: '', password: '' });
const failure = ref<{ key: string; code: string | null } | null>(null);
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);

// A message left by the legacy password step (an expired or used proof), or the error the external sign-in callback
// left in the address: shown once, here.
onMounted(async () => {
  const key = takeSignInNotice();
  const code = typeof route.query.error === 'string' ? route.query.error : '';
  if (key) {
    failure.value = { key, code: 'notice' };
  } else if (code !== '') {
    failure.value = { key: errorMessageKey({ status: 400, code }), code };
  }
  if (failure.value) {
    await nextTick();
    notice.value?.focus();
  }
});

// An external sign-in is a whole-page navigation to the provider and back; the form only carries the settings.
function start(provider: ExternalProvider) {
  const url = new URL(`/api/account/${provider.id}/`, window.location.href);
  url.searchParams.set('returnUrl', '/');
  if (remember.value) {
    url.searchParams.set('rememberMe', 'true');
  }
  window.location.href = url.toString();
}

async function focusFirstError() {
  await nextTick();
  if (fieldErrors.email) {
    document.getElementById('si-email')?.focus();
  } else if (fieldErrors.password) {
    document.getElementById('si-password')?.focus();
  } else {
    notice.value?.focus();
  }
}

async function submit() {
  failure.value = null;
  fieldErrors.email = email.value.trim() ? '' : 'common.field.required';
  fieldErrors.password = password.value ? '' : 'common.field.required';
  if (fieldErrors.email || fieldErrors.password) {
    await focusFirstError();
    return;
  }

  busy.value = true;
  const account = email.value.trim();
  const result = await login({ identifier: account, password: password.value, rememberMe: remember.value });
  if (result.ok) {
    await session.refresh();
    busy.value = false;
    if (session.me.value) {
      await router.push('/');
      return;
    }

    failure.value = { key: 'common.error.generic', code: null };
  } else {
    busy.value = false;
    const step = result.code === 'Account.PasswordChangeRequired' ? legacyStepFrom(result, account, remember.value) : null;
    if (step) {
      startLegacyStep(step);
      password.value = '';
      await router.push('/account/new-password');
      return;
    }

    failure.value = { key: errorMessageKey(result), code: result.code };
  }

  await focusFirstError();
}

async function resend() {
  busy.value = true;
  const address = email.value.trim();
  const result = await resendConfirmation(address);
  busy.value = false;
  if (result.ok) {
    await router.push({ path: '/account/check-mail', state: { email: address } });
  } else {
    failure.value = { key: errorMessageKey(result), code: result.code };
    await focusFirstError();
  }
}
</script>

<template>
  <form class="signin" novalidate @submit.prevent="submit">
    <h2 v-if="landing" class="signin-title">{{ t('account.login.title') }}</h2>
    <template v-else>
      <h1 tabindex="-1">{{ t('account.login.title') }}</h1>
      <p class="sub">{{ t('account.login.subtitle') }}</p>
    </template>
    <template v-if="providers?.length">
      <button v-for="provider in providers" :key="provider.id" type="button" class="btn ghost" @click="start(provider)">
        {{ t('account.login.withProvider', { name: provider.displayName }) }}
      </button>
      <div class="or">{{ t('account.login.orEmail') }}</div>
    </template>
    <NoticeBox ref="notice" :visible="failure !== null" :tone="['Account.EmailNotConfirmed', 'Account.EmailNotVerified', 'notice'].includes(failure?.code ?? '') ? 'warn' : 'bad'">
      <span>{{ failure ? t(failure.key) : '' }}</span>
      <button v-if="failure?.code === 'Account.EmailNotConfirmed'" type="button" class="linkbtn" :disabled="busy" @click="resend">
        {{ t('account.login.resend') }}
      </button>
    </NoticeBox>
    <TextField
      id="si-email" v-model="email" :label="t('account.login.email')" type="text" autocomplete="username"
      inputmode="text" :error="fieldErrors.email ? t(fieldErrors.email) : ''"
    />
    <PasswordField
      id="si-password" v-model="password" :label="t('account.login.password')" autocomplete="current-password"
      :error="fieldErrors.password ? t(fieldErrors.password) : ''"
    />
    <p class="alt forgot"><RouterLink to="/account/forgot-password">{{ t('account.login.forgot') }}</RouterLink></p>
    <label class="row"><input v-model="remember" type="checkbox"> {{ t('account.login.remember') }}</label>
    <div v-if="!landing" class="grow" />
    <button class="btn" type="submit" :disabled="busy">{{ busy ? t('account.login.submitting') : t('account.login.submit') }}</button>
    <p v-if="page?.open" class="alt">
      {{ t('account.login.newHere') }} <RouterLink to="/account/register">{{ t('account.login.createAccount') }}</RouterLink>
    </p>
  </form>
</template>
