<script setup lang="ts">
import { useI18n } from 'vue-i18n';

defineEmits<{ insert: [] }>();
const { t } = useI18n();
</script>

<template>
  <div>
    <button type="button" class="link" data-testid="wizard-insert-template" @click="$emit('insert')">{{ t('shell.wizard.insertTemplate') }}</button>
    <span class="muted"> · {{ t('shell.wizard.insertTemplateNote') }}</span>
  </div>
</template>
