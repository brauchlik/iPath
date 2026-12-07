<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { ruleLabelKey, ruleMet } from '../account/passwordRules';
import type { PasswordRule } from '../api/types';

// The server's password rules as a live checklist. Shown by PasswordField under its own input, or (rules-below) by the page under the new-password and the
// confirm field together: then `id` is the new-password field's id plus "-rules", which that field's aria-describedby names.
defineProps<{ id: string; rules: readonly PasswordRule[]; value: string }>();
const { t } = useI18n();
</script>

<template>
  <ul :id="id" class="rules" :aria-label="t('account.password.rulesTitle')">
    <li v-for="rule in rules" :key="rule.rule" :class="{ ok: ruleMet(rule, value) }" :data-rule="rule.rule">
      {{ t(ruleLabelKey(rule), { min: rule.min ?? 0 }) }}
      <span class="sr-only">{{ ruleMet(rule, value) ? t('account.password.ruleMet') : t('account.password.ruleNotMet') }}</span>
    </li>
  </ul>
</template>
