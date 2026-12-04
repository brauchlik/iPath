<script setup lang="ts">
import { useI18n } from 'vue-i18n';

defineProps<{ options: { code: string; label: string }[] }>();
const caseType = defineModel<string | null>({ required: true });
const { t } = useI18n();
</script>

<template>
  <fieldset class="field types" data-testid="wizard-types">
    <legend class="lbl">{{ t('shell.wizard.caseType') }}</legend>
    <div class="chips">
      <button v-for="option in options" :key="option.code" type="button" class="chip" :class="{ on: caseType === option.code }"
              :aria-pressed="caseType === option.code" @click="caseType = caseType === option.code ? null : option.code"
      >
        {{ option.label }}
      </button>
    </div>
  </fieldset>
</template>
