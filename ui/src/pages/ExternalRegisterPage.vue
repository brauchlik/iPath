<script setup lang="ts">
import { nextTick, onMounted, reactive, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { completeExternalRegistration, getPendingExternalSignIn } from '../api/account';
import { errorMessageKey } from '../account/errorMessages';
import NoticeBox from '../components/NoticeBox.vue';
import PublicLayout from '../components/PublicLayout.vue';
import { followAccountLanguage } from '../session/accountLanguage';
import { useSession } from '../session/useSession';
import TextField from '../components/TextField.vue';

const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const session = useSession();
const provider = route.params.provider as string;

const form = reactive({ userName: '', firstName: '', familyName: '' });
const busy = ref(false);
const errors = reactive({ userName: '' });
const failureKey = ref('');
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);
// GOOG2: what the provider verified, for display only (the account is made from the provider's own claim, whatever this page sends).
const verified = ref<{ email: string; providerName: string } | null>(null);

onMounted(async () => {
  const result = await getPendingExternalSignIn(provider);
  if (!result.ok) {
    failureKey.value = errorMessageKey(result);
    return;
  }

  verified.value = { email: result.data.email, providerName: result.data.providerDisplayName };
  // The names are a start: whatever the person has already typed stays.
  form.firstName ||= result.data.givenName ?? '';
  form.familyName ||= result.data.familyName ?? '';
});

// The callback passes only a path on this site (anything else is already clamped server-side); the rest goes home.
function destination(): string {
  const value = route.query.returnUrl;
  const clean = typeof value === 'string' && value.startsWith('/') && !value.startsWith('//')
    && !Array.from(value).some((c) => c.charCodeAt(0) < 32 || c.charCodeAt(0) === 127);
  return clean ? value : '/';
}

function validate() {
  errors.userName = '';
  failureKey.value = '';
  if (!form.userName.trim()) {
    errors.userName = 'common.field.required';
  } else if (form.userName.includes('@')) {
    errors.userName = 'error.Account.UserNameContainsAt';
  }
}

async function focusError() {
  await nextTick();
  if (errors.userName) {
    document.getElementById('ext-user-name')?.focus();
  } else {
    notice.value?.focus();
  }
}

async function submit() {
  validate();
  if (errors.userName) {
    await focusError();
    return;
  }

  busy.value = true;
  const result = await completeExternalRegistration(provider, {
    userName: form.userName.trim(),
    firstName: form.firstName.trim() || null,
    familyName: form.familyName.trim() || null,
  });
  if (result.ok) {
    // The completion signed the person in: the session state must know it before the guards look at it (as the
    // password sign-in does), or the router sends the person back to the sign-in page.
    await session.refresh();
    await followAccountLanguage();
    busy.value = false;
    await router.push(destination());
    return;
  }

  busy.value = false;

  if (['Account.UserNameTaken', 'Account.UserNameContainsAt', 'Account.InvalidUserName', 'Account.EmailIsUserName'].includes(result.code ?? '')) {
    errors.userName = errorMessageKey(result);
  } else {
    failureKey.value = errorMessageKey(result);
  }
  await focusError();
}
</script>

<template>
  <PublicLayout card="narrow">
    <form class="stack" novalidate @submit.prevent="submit">
      <h1 tabindex="-1">{{ t('account.external.title') }}</h1>
      <p class="sub">{{ t('account.external.subtitle', { provider: verified?.providerName ?? t('account.external.theProvider') }) }}</p>
      <NoticeBox ref="notice" :visible="failureKey !== ''">
        <span>{{ failureKey ? t(failureKey) : '' }}</span>
      </NoticeBox>
      <TextField
        v-if="verified" id="ext-email" :model-value="verified.email" :label="t('account.external.email')"
        :hint="t('account.external.verifiedBy', { provider: verified.providerName })" readonly
      />
      <TextField
        id="ext-user-name" v-model="form.userName" :label="t('account.register.userName')"
        :hint="t('account.register.userNameHint')" autocomplete="username" :maxlength="50"
        :error="errors.userName ? t(errors.userName) : ''"
      />
      <div class="grid2">
        <TextField id="ext-first-name" v-model="form.firstName" :label="t('account.register.firstName')" autocomplete="given-name" :maxlength="100" />
        <TextField id="ext-family-name" v-model="form.familyName" :label="t('account.register.familyName')" autocomplete="family-name" :maxlength="100" />
      </div>
      <div class="grow" />
      <button data-testid="ext-complete" class="btn" type="submit" :disabled="busy">
        {{ busy ? t('account.external.submitting') : t('account.external.submit') }}
      </button>
    </form>
  </PublicLayout>
</template>
