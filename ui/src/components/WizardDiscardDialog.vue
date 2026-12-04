<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';

defineProps<{ what: string }>();
defineEmits<{ discard: [] }>();
const { t } = useI18n();
const dialog = ref<HTMLDialogElement | null>(null);

defineExpose({ show: () => dialog.value?.showModal(), close: () => dialog.value?.close() });
</script>

<template>
  <dialog ref="dialog" class="wz-confirm" aria-labelledby="wz-confirm-h">
    <h2 id="wz-confirm-h">{{ t('shell.wizard.discardTitle') }}</h2>
    <p>{{ t('shell.wizard.discardText', { what }) }}</p>
    <div class="row">
      <button type="button" class="wbtn ghost" @click="dialog?.close()">{{ t('shell.wizard.keep') }}</button>
      <button type="button" class="wbtn danger" @click="$emit('discard')">{{ t('shell.wizard.discardConfirm') }}</button>
    </div>
  </dialog>
</template>
