<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import ModalDialog from './ModalDialog.vue';

// TASK1c: the reason of a return (required), a decline or a cancel (optional), at most 500 characters. The page that opens it makes the call.
const props = defineProps<{ title: string; confirmLabel: string; required: boolean; failure?: string; busy?: boolean }>();
const emit = defineEmits<{ close: []; confirm: [reason: string] }>();
const { t } = useI18n();
const reason = ref('');
const missing = ref(false);

function send() {
  const text = reason.value.trim();
  missing.value = props.required && text === '';
  if (!missing.value) emit('confirm', text);
}
</script>

<template>
  <ModalDialog :title="title" @close="emit('close')">
    <form data-testid="task-reason" @submit.prevent="send">
      <div class="field">
        <label class="lbl" for="task-reason-text">{{ required ? t('shell.tasks.reason.required') : t('shell.tasks.reason.optional') }}</label>
        <textarea id="task-reason-text" v-model="reason" class="inp" rows="4" maxlength="500" :aria-invalid="missing ? 'true' : undefined" data-testid="task-reason-text" />
      </div>
      <p v-if="missing" class="err" role="alert" data-testid="task-reason-missing">{{ t('error.Task.ReasonRequired') }}</p>
      <p v-if="failure" class="err" role="alert" data-testid="task-reason-error">{{ failure }}</p>
    </form>
    <template #footer="{ close }">
      <button type="button" class="sbtn" @click="close()">{{ t('common.cancel') }}</button>
      <button type="button" class="sbtn pri" :disabled="busy" data-testid="task-reason-send" @click="send">{{ confirmLabel }}</button>
    </template>
  </ModalDialog>
</template>
