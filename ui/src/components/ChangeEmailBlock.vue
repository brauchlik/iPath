<script setup lang="ts">
import { nextTick, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { mapEmailFailure, validateEmailChange, type EmailFieldName } from '../account/changeEmail';
import { requestEmailChange } from '../api/account';
import PasswordField from './PasswordField.vue';
import TextField from './TextField.vue';

// EMAIL3: "Change email address" for the signed-in person (Security page). The new address and the current password go to the server (a system admin is also asked
// for the authenticator code by the step-up dialog); a link goes to the new address and the account keeps its address until the link is used. The answer is the
// same whether or not the address can be used, so this form says "if it can be used". The two fields live in this component only and the password is emptied
// after every attempt that reached the server.
const props = defineProps<{ currentEmail: string }>();
const { t } = useI18n();
const email = ref('');
const current = ref('');
const busy = ref(false);
const problem = ref<{ field: EmailFieldName; key: string } | null>(null);
const sent = ref(false);

const errorFor = (field: EmailFieldName) => (problem.value?.field === field ? t(problem.value.key) : '');
const ids: Record<Exclude<EmailFieldName, 'form'>, string> = { email: 'ce-email', current: 'ce-current' };

async function submit() {
  sent.value = false;
  problem.value = validateEmailChange({ email: email.value, current: current.value }, props.currentEmail);
  if (!problem.value) {
    busy.value = true;
    const result = await requestEmailChange(email.value.trim(), current.value);
    busy.value = false;
    current.value = '';
    if (result.ok) {
      email.value = '';
      sent.value = true;
      return;
    }

    problem.value = mapEmailFailure(result);
  }

  await nextTick();
  const field = problem.value?.field;
  if (field && field !== 'form') document.getElementById(ids[field])?.focus();
}
</script>

<template>
  <section id="change-email" class="grp" data-testid="security-email">
    <h2>{{ t('security.email.title') }}</h2>
    <form class="body" novalidate @submit.prevent="submit">
      <p class="sub">{{ t('security.email.intro') }}</p>
      <p v-if="errorFor('form')" class="err" role="alert" data-testid="security-email-error">{{ errorFor('form') }}</p>
      <TextField id="ce-email" v-model="email" type="email" inputmode="email" autocomplete="email" :label="t('security.email.new')" :error="errorFor('email')" />
      <PasswordField id="ce-current" v-model="current" :label="t('security.password.current')" autocomplete="current-password" :error="errorFor('current')" />
      <p class="hint">{{ t('security.email.effect') }}</p>
      <p v-if="sent" class="note ok" role="status" data-testid="security-email-sent">{{ t('security.email.sent') }}</p>
      <p class="actions">
        <button type="submit" class="sbtn pri" :disabled="busy" data-testid="security-email-submit">{{ t('security.email.submit') }}</button>
      </p>
    </form>
  </section>
</template>

<style scoped>
.body { padding: 10px 14px 14px; max-width: 34em; }
.hint { font-size: 12.5px; color: var(--text-3); margin: 6px 0; }
.actions { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
</style>
