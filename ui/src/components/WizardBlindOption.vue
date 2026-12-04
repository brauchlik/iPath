<script setup lang="ts">
import { useI18n } from 'vue-i18n';

const blindOpinions = defineModel<boolean>({ required: true });
const { t } = useI18n();
</script>

<template>
  <div class="field blindopt">
    <label class="row start">
      <input v-model="blindOpinions" type="checkbox" data-testid="wizard-blind" aria-describedby="wz-blind-hint">
      <span>{{ t('shell.wizard.blindOpinions') }}</span>
    </label>
    <small id="wz-blind-hint" class="hintline">{{ t('shell.wizard.blindOpinionsHint') }}</small>
  </div>
</template>
