<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import Icon from './Icon.vue';

defineProps<{ groupName: string; saved: boolean }>();
defineEmits<{ close: []; discard: [] }>();
const { t } = useI18n();
</script>

<template>
  <header class="wz-top">
    <button type="button" class="wz-x" data-testid="wizard-close" :aria-label="t('shell.wizard.close')" :title="t('shell.wizard.close')" @click="$emit('close')"><Icon name="close" /></button>
    <div class="wz-t">
      <b>{{ t('shell.wizard.newCase') }}</b><small>{{ groupName }}</small>
    </div>
    <span class="wz-saved" role="status">{{ saved ? t('shell.wizard.saved') : t('shell.wizard.notSaved') }}</span>
    <button v-if="saved" type="button" class="wz-discard" :aria-label="t('shell.wizard.discard')" @click="$emit('discard')">
      <Icon name="delete" size="18" /><span class="wz-dl"> {{ t('shell.wizard.discard') }}</span>
    </button>
  </header>
</template>
