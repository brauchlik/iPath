<script setup lang="ts">
import { computed, nextTick, reactive, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import { register } from '../api/account';
import type { ApiFailure } from '../api/http';
import { errorMessageKey } from '../account/errorMessages';
import { brokenRules } from '../account/passwordRules';
import { repeatProblem } from '../account/passwordRepeat';
import { usePasswordRules } from '../account/usePasswordRules';
import { useRegistration } from '../account/useRegistration';
import { readingMinutes } from '../account/readingMinutes';
import CommunityChip from '../components/CommunityChip.vue';
import ExternalSignIn from '../components/ExternalSignIn.vue';
import MarkdownView from '../components/MarkdownView.vue';
import PublicLayout from '../components/PublicLayout.vue';
import NoticeBox from '../components/NoticeBox.vue';
import PasswordField from '../components/PasswordField.vue';
import PasswordRules from '../components/PasswordRules.vue';
import TextField from '../components/TextField.vue';

type Field = 'firstName' | 'familyName' | 'email' | 'userName' | 'password' | 'repeat' | 'terms' | 'message';
const fieldOrder: Field[] = ['firstName', 'familyName', 'email', 'userName', 'password', 'repeat', 'terms', 'message'];
const fieldIds: Record<Field, string> = {
  firstName: 'rg-first-name',
  familyName: 'rg-family-name',
  email: 'rg-email',
  userName: 'rg-user-name',
  password: 'rg-password',
  repeat: 'rg-repeat',
  terms: 'rg-terms',
  message: 'rg-message',
};
// ProblemDetails field names as the server sends them, lower-cased.
const serverFields: Record<string, Field> = {
  email: 'email',
  username: 'userName',
  password: 'password',
  firstname: 'firstName',
  familyname: 'familyName',
  message: 'message',
};

const { t } = useI18n();
const router = useRouter();
const registration = useRegistration();
const page = registration.page;
void registration.retryIfFailed();
const { rules: passwordRules } = usePasswordRules();

const form = reactive({ firstName: '', familyName: '', email: '', userName: '', password: '', repeat: '', message: '' });
const showPassword = ref(false);
const accepted = ref(false);
const messageOpen = ref(false);
const messageBox = ref<HTMLTextAreaElement | null>(null);
const busy = ref(false);
const errors = reactive<Partial<Record<Field, string>>>({});
const failureKey = ref('');
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);
const closedHeading = ref<HTMLElement | null>(null);

const joining = computed(() => (page.value?.open ? page.value.name : null));
const general = computed(() => page.value?.generalTerms ?? null);
const community = computed(() => page.value?.communityTerms ?? null);
const acceptKey = computed(() =>
  general.value && community.value
    ? 'account.register.acceptBoth'
    : general.value
      ? 'account.register.acceptGeneral'
      : 'account.register.acceptCommunity',
);

function clearErrors() {
  for (const field of fieldOrder) {
    delete errors[field];
  }
  failureKey.value = '';
}

async function openMessage() {
  messageOpen.value = !messageOpen.value;
  if (messageOpen.value) {
    await nextTick();
    messageBox.value?.focus();
  }
}

async function focusFirstError() {
  if (errors.message) messageOpen.value = true;
  await nextTick();
  const first = fieldOrder.find((f) => errors[f]);
  if (first) {
    document.getElementById(fieldIds[first])?.focus();
  } else if (closedHeading.value) {
    closedHeading.value.focus();
  } else {
    notice.value?.focus();
  }
}

function validate() {
  if (!form.firstName.trim()) errors.firstName = 'common.field.required';
  if (!form.familyName.trim()) errors.familyName = 'common.field.required';
  if (!form.email.trim()) errors.email = 'common.field.required';
  if (!form.userName.trim()) errors.userName = 'common.field.required';
  else if (form.userName.includes('@')) errors.userName = 'error.Account.UserNameContainsAt';
  if (!form.password) errors.password = 'error.Account.PasswordRequired';
  else if (brokenRules(passwordRules.value ?? [], form.password).length > 0) errors.password = 'error.Account.WeakPassword';
  else errors.repeat = repeatProblem(form.password, form.repeat) || undefined;
  if ((general.value || community.value) && !accepted.value) errors.terms = 'account.register.termsRequired';
}

async function showFailure(result: ApiFailure) {
  if (result.code === 'Terms.Outdated' || result.code === 'Community.RegistrationClosed') {
    accepted.value = false;
    await registration.reload();
    failureKey.value = errorMessageKey(result);
    return;
  }

  if (result.code === 'Account.UserNameTaken') {
    errors.userName = errorMessageKey(result);
    return;
  }

  if (result.code === 'Account.EmailIsUserName') {
    errors.email = errorMessageKey(result);
    return;
  }

  const key = result.code === 'Profile.NamesRequired' ? 'common.field.required' : errorMessageKey(result);
  const fields = Object.keys(result.errors)
    .map((name) => serverFields[name.toLowerCase()])
    .filter((f): f is Field => f !== undefined);
  if (result.status === 400 && result.code !== null && fields.length > 0) {
    for (const field of fields) {
      errors[field] = key;
    }
  } else {
    failureKey.value = errorMessageKey(result);
  }
}

async function submit() {
  clearErrors();
  validate();
  if (fieldOrder.some((f) => errors[f])) {
    await focusFirstError();
    return;
  }

  busy.value = true;
  const email = form.email.trim();
  const result = await register({
    email,
    password: form.password,
    userName: form.userName.trim(),
    firstName: form.firstName.trim(),
    familyName: form.familyName.trim(),
    message: form.message.trim() || null,
    generalTermsVersion: general.value?.version ?? null,
    communityTermsVersion: community.value?.version ?? null,
  });
  busy.value = false;
  if (result.ok) {
    await router.push({ path: '/account/check-mail', state: { email } });
    return;
  }

  await showFailure(result);
  await focusFirstError();
}
</script>

<template>
  <PublicLayout card="wide" hide-register>
    <div v-if="!page && !registration.failed.value" class="stack" aria-busy="true">
      <p class="sub">{{ t('common.loading') }}</p>
    </div>
    <div v-else-if="!page" class="stack">
      <h1 tabindex="-1">{{ t('account.register.title') }}</h1>
      <div class="note bad">{{ t('common.error.generic') }}</div>
    </div>
    <div v-else-if="!page.open" class="stack">
      <h1 ref="closedHeading" tabindex="-1">{{ t('account.register.closedTitle') }}</h1>
      <p class="sub">{{ t('account.register.closedText') }}</p>
      <div class="grow" />
      <RouterLink class="btn ghost" to="/login">{{ t('account.register.signIn') }}</RouterLink>
    </div>
    <form v-else class="stack" novalidate @submit.prevent="submit">
      <h1 tabindex="-1">{{ t('account.register.title') }}</h1>
      <p class="sub">{{ t('account.register.subtitle') }}</p>
      <CommunityChip v-if="joining" :name="joining" />
      <ExternalSignIn sign-up />
      <NoticeBox ref="notice" :visible="failureKey !== ''">
        <span>{{ failureKey ? t(failureKey) : '' }}</span>
      </NoticeBox>
      <div class="grid2">
        <TextField
          :id="fieldIds.firstName" v-model="form.firstName" :label="t('account.register.firstName')"
          autocomplete="given-name" :maxlength="100" :error="errors.firstName ? t(errors.firstName) : ''"
        />
        <TextField
          :id="fieldIds.familyName" v-model="form.familyName" :label="t('account.register.familyName')"
          autocomplete="family-name" :maxlength="100" :error="errors.familyName ? t(errors.familyName) : ''"
        />
      </div>
      <TextField
        :id="fieldIds.email" v-model="form.email" :label="t('account.register.email')" type="email" autocomplete="email"
        inputmode="email" :maxlength="256" :error="errors.email ? t(errors.email) : ''"
      />
      <TextField
        :id="fieldIds.userName" v-model="form.userName" :label="t('account.register.userName')"
        :hint="t('account.register.userNameHint')" autocomplete="username" :maxlength="50"
        :error="errors.userName ? t(errors.userName) : ''"
      />
      <PasswordField
        :id="fieldIds.password" v-model="form.password" v-model:visible="showPassword" :label="t('account.register.password')"
        autocomplete="new-password" :rules="passwordRules" rules-below :controls="fieldIds.repeat" :error="errors.password ? t(errors.password) : ''"
      />
      <PasswordField
        :id="fieldIds.repeat" v-model="form.repeat" v-model:visible="showPassword" :label="t('account.password.repeat')"
        autocomplete="new-password" no-toggle :error="errors.repeat ? t(errors.repeat) : ''"
      />
      <PasswordRules v-if="passwordRules" :id="`${fieldIds.password}-rules`" :rules="passwordRules" :value="form.password" />
      <template v-if="general || community">
        <h2 class="secttl">{{ t('account.register.termsTitle') }}</h2>
        <details v-if="general" class="terms" data-testid="general-terms" open>
          <summary>
            {{ t('account.register.generalTitle') }}
            <small>{{ t('account.register.termsMeta', { version: general.version, minutes: readingMinutes(general.text) }) }}</small>
          </summary>
          <MarkdownView class="tbody" tabindex="0" :source="general.text" :heading-offset="2" />
        </details>
        <details v-if="community" class="terms" data-testid="community-terms">
          <summary>
            {{ t('account.register.communityTitle', { name: page.name ?? '' }) }}
            <small>{{ t('account.register.termsMeta', { version: community.version, minutes: readingMinutes(community.text) }) }}</small>
          </summary>
          <MarkdownView class="tbody" tabindex="0" :source="community.text" :heading-offset="2" />
        </details>
        <label class="row start terms-accept">
          <input
            :id="fieldIds.terms" v-model="accepted" type="checkbox" :aria-invalid="errors.terms ? 'true' : undefined"
            :aria-describedby="errors.terms ? 'rg-terms-error' : undefined"
          >
          <span>{{ t(acceptKey) }}</span>
        </label>
        <p v-if="errors.terms" id="rg-terms-error" class="err terms-err">{{ t(errors.terms) }}</p>
      </template>
      <button
        v-if="joining" type="button" class="linkbtn disclose" :aria-expanded="messageOpen ? 'true' : 'false'" aria-controls="rg-message-field"
        @click="openMessage"
      >
        {{ t('account.register.addMessage') }}
      </button>
      <div v-if="joining" v-show="messageOpen" id="rg-message-field" class="field">
        <div class="lbl"><label :for="fieldIds.message">{{ t('account.register.message') }}</label></div>
        <textarea
          :id="fieldIds.message" ref="messageBox" v-model="form.message" class="inp" maxlength="2000" rows="3"
          :aria-invalid="errors.message ? 'true' : undefined"
          :aria-describedby="errors.message ? 'rg-message-error' : 'rg-message-hint'"
        />
        <p v-if="errors.message" id="rg-message-error" class="err">{{ t(errors.message) }}</p>
        <p v-else id="rg-message-hint" class="hintline">{{ t('account.register.messageHint') }}</p>
      </div>
      <div class="grow" />
      <button class="btn" type="submit" :disabled="busy">
        {{ busy ? t('account.register.submitting') : t('account.register.submit') }}
      </button>
      <p class="alt">
        {{ t('account.register.haveAccount') }} <RouterLink to="/login">{{ t('account.register.signIn') }}</RouterLink>
      </p>
    </form>
  </PublicLayout>
</template>
