<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import ModalDialog from './ModalDialog.vue';

// Asks once before something that is hard to undo (unpublish, mark all as read, remove a member).
defineProps<{ title: string; message: string; confirmLabel: string }>();
const emit = defineEmits<{ confirm: []; cancel: [] }>();
const { t } = useI18n();
</script>

<template>
  <ModalDialog :title="title" @close="emit('cancel')">
    <p class="md-message" data-testid="confirm-message">{{ message }}</p>
    <template #footer="{ close }">
      <button type="button" class="sbtn" data-testid="confirm-cancel" @click="close()">{{ t('common.cancel') }}</button>
      <button type="button" class="sbtn pri" data-testid="confirm-ok" @click="emit('confirm')">{{ confirmLabel }}</button>
    </template>
  </ModalDialog>
</template>
