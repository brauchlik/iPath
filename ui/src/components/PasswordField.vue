<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { ruleLabelKey, ruleMet } from '../account/passwordRules';
import type { PasswordRule } from '../api/types';

const props = defineProps<{
  id: string;
  label: string;
  autocomplete: 'current-password' | 'new-password';
  // The server's rules, listed and checked live; none (null or left out) shows no list.
  rules?: readonly PasswordRule[] | null;
  error?: string;
  // PWD1: a "repeat" field shares the show/hide state of the new-password field above it: that field and this one use
  // v-model:visible together, and this one hides its own button (no-toggle). `controls` names the other input for the button.
  noToggle?: boolean;
  controls?: string;
}>();
const model = defineModel<string>({ required: true });
const visible = defineModel<boolean>('visible', { default: false });
const { t } = useI18n();

const describedBy = () =>
  [props.rules ? `${props.id}-rules` : '', props.error ? `${props.id}-error` : ''].filter(Boolean).join(' ') || undefined;
</script>

<template>
  <div class="field">
    <div class="lbl"><label :for="id">{{ label }}</label></div>
    <div class="pw">
      <input
        :id="id"
        v-model="model"
        class="inp"
        :type="visible ? 'text' : 'password'"
        :autocomplete="autocomplete"
        :aria-invalid="error ? 'true' : undefined"
        :aria-describedby="describedBy()"
      >
      <button v-if="!noToggle" type="button" class="eye" :aria-controls="controls ? `${id} ${controls}` : id" @click="visible = !visible">
        {{ visible ? t('common.hidePassword') : t('common.showPassword') }}
      </button>
    </div>
    <p v-if="error" :id="`${id}-error`" class="err">{{ error }}</p>
    <ul v-if="rules" :id="`${id}-rules`" class="rules" :aria-label="t('account.password.rulesTitle')">
      <li v-for="rule in rules" :key="rule.rule" :class="{ ok: ruleMet(rule, model) }" :data-rule="rule.rule">
        {{ t(ruleLabelKey(rule), { min: rule.min ?? 0 }) }}
        <span class="sr-only">{{ ruleMet(rule, model) ? t('account.password.ruleMet') : t('account.password.ruleNotMet') }}</span>
      </li>
    </ul>
  </div>
</template>
