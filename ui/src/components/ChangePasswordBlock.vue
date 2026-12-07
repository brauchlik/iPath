<script setup lang="ts">
import { nextTick, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { mapFailure, validateChange, type PasswordFieldName } from '../account/changePassword';
import { usePasswordRules } from '../account/usePasswordRules';
import { changePassword } from '../api/account';
import PasswordField from './PasswordField.vue';
import PasswordRules from './PasswordRules.vue';

// ACCT1: "Change password" for the signed-in person. The server needs the current password (a wrong one counts towards the sign-in lockout) and sends the same
// answers as everywhere; the three fields live in this component only and are emptied after every attempt that reached the server. After a change this
// browser stays signed in; the account's other browser sessions end (new security stamp, read within a few minutes); paired phones and API tokens are not touched.
const { t } = useI18n();
const { rules } = usePasswordRules();
const current = ref('');
const next = ref('');
const repeat = ref('');
const busy = ref(false);
const problem = ref<{ field: PasswordFieldName; key: string } | null>(null);
const done = ref(false);

const errorFor = (field: PasswordFieldName) => (problem.value?.field === field ? t(problem.value.key) : '');
const ids: Record<Exclude<PasswordFieldName, 'form'>, string> = { current: 'cp-current', new: 'cp-new', repeat: 'cp-repeat' };

async function submit() {
  done.value = false;
  problem.value = validateChange({ current: current.value, next: next.value, repeat: repeat.value }, rules.value);
  if (!problem.value) {
    busy.value = true;
    const result = await changePassword(current.value, next.value);
    busy.value = false;
    if (result.ok) {
      current.value = '';
      next.value = '';
      repeat.value = '';
      done.value = true;
      return;
    }

    problem.value = mapFailure(result);
    current.value = '';
    next.value = '';
    repeat.value = '';
  }

  await nextTick();
  const field = problem.value?.field;
  if (field && field !== 'form') document.getElementById(ids[field])?.focus();
}
</script>

<template>
  <section class="grp" data-testid="security-password">
    <h2>{{ t('security.password.title') }}</h2>
    <form class="body" novalidate @submit.prevent="submit">
      <p class="sub">{{ t('security.password.intro') }}</p>
      <p v-if="errorFor('form')" class="err" role="alert" data-testid="security-password-error">{{ errorFor('form') }}</p>
      <PasswordField id="cp-current" v-model="current" :label="t('security.password.current')" autocomplete="current-password" :error="errorFor('current')" />
      <PasswordField id="cp-new" v-model="next" :label="t('security.password.new')" autocomplete="new-password" :rules="rules" rules-below :error="errorFor('new')" />
      <PasswordField id="cp-repeat" v-model="repeat" :label="t('security.password.repeat')" autocomplete="new-password" :error="errorFor('repeat')" />
      <PasswordRules v-if="rules" id="cp-new-rules" :rules="rules" :value="next" />
      <p class="hint">{{ t('security.password.effect') }}</p>
      <p v-if="done" class="note ok" role="status" data-testid="security-password-done">{{ t('security.password.done') }}</p>
      <p class="actions">
        <button type="submit" class="sbtn pri" :disabled="busy" data-testid="security-password-submit">{{ t('security.password.submit') }}</button>
      </p>
    </form>
  </section>
</template>

<style scoped>
.body { padding: 10px 14px 14px; max-width: 34em; }
.hint { font-size: 12.5px; color: var(--text-3); margin: 6px 0; }
.actions { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
</style>
