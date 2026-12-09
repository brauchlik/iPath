<script setup lang="ts">
import { computed, nextTick, onMounted, reactive, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { completeExternalRegistration, getPendingExternalSignIn } from '../api/account';
import { errorMessageKey } from '../account/errorMessages';
import { useRegistration } from '../account/useRegistration';
import CommunityChip from '../components/CommunityChip.vue';
import NoticeBox from '../components/NoticeBox.vue';
import PublicLayout from '../components/PublicLayout.vue';
import RegistrationTerms from '../components/RegistrationTerms.vue';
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
const errors = reactive({ userName: '', terms: '' });
const failureKey = ref('');
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);
// GOOG2: what the provider verified, for display only (the account is made from the provider's own claim, whatever this page sends).
const verified = ref<{ email: string; providerName: string } | null>(null);

// GOOG3: with a default community that takes registrations the person files the application to it, as the front-page registration does: the
// page shows its name and the terms (the front page's own answer) and posts the versions shown. Without one, none of this appears.
const registration = useRegistration();
const joining = computed(() => (registration.page.value?.open ? registration.page.value.name : null));
const general = computed(() => (joining.value ? registration.page.value?.generalTerms ?? null : null));
const community = computed(() => (joining.value ? registration.page.value?.communityTerms ?? null : null));
const accepted = ref(false);

onMounted(async () => {
  void registration.retryIfFailed();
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
  errors.terms = '';
  failureKey.value = '';
  if (!form.userName.trim()) {
    errors.userName = 'common.field.required';
  } else if (form.userName.includes('@')) {
    errors.userName = 'error.Account.UserNameContainsAt';
  }
  if ((general.value || community.value) && !accepted.value) {
    errors.terms = 'account.register.termsRequired';
  }
}

async function focusError() {
  await nextTick();
  if (errors.userName) {
    document.getElementById('ext-user-name')?.focus();
  } else if (errors.terms) {
    document.getElementById('ext-terms')?.focus();
  } else {
    notice.value?.focus();
  }
}

async function submit() {
  await registration.ready();
  validate();
  if (errors.userName || errors.terms) {
    await focusError();
    return;
  }

  busy.value = true;
  const result = await completeExternalRegistration(provider, {
    userName: form.userName.trim(),
    firstName: form.firstName.trim() || null,
    familyName: form.familyName.trim() || null,
    ...(joining.value ? { generalTermsVersion: general.value?.version ?? null, communityTermsVersion: community.value?.version ?? null } : {}),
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
  } else if (result.code === 'Terms.Outdated') {
    // The terms changed (or the page's copy is gone) since the page was loaded: show the current ones again.
    accepted.value = false;
    await registration.reload();
    failureKey.value = errorMessageKey(result);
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
      <CommunityChip v-if="joining" :name="joining" />
      <RegistrationTerms
        id="ext-terms" v-model="accepted" :general="general" :community="community" :community-name="joining"
        :error="errors.terms ? t(errors.terms) : ''"
      />
      <div class="grow" />
      <button data-testid="ext-complete" class="btn" type="submit" :disabled="busy">
        {{ busy ? t('account.external.submitting') : t('account.external.submit') }}
      </button>
    </form>
  </PublicLayout>
</template>
