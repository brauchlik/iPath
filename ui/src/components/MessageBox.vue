<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { sendMessage } from '../api/notifications';
import Icon from './Icon.vue';

// "Send message" (mockup 09): a short plain text that arrives in the other person's notifications in iPath, never by mail.
// caseId: "About this case", offered and ticked when the box is opened from a case.
const props = defineProps<{ userId: string; name: string; caseId?: string | null }>();
const emit = defineEmits<{ done: [sent: boolean] }>();
const { t } = useI18n();
const maxLength = 2000;
const text = ref('');
const about = ref(true);
const state = ref<'editing' | 'sending' | 'sent' | 'refused' | 'error' | 'tooMany'>('editing');
const area = ref<HTMLTextAreaElement | null>(null);
const canSend = computed(() => text.value.trim().length > 0 && state.value !== 'sending');

async function send() {
  if (!canSend.value) return;
  state.value = 'sending';
  const result = await sendMessage(props.userId, text.value, props.caseId && about.value ? props.caseId : null);
  if (result.ok) {
    state.value = 'sent';
    window.setTimeout(() => emit('done', true), 900);
    return;
  }

  state.value = result.status === 403 ? 'refused' : result.status === 429 ? 'tooMany' : 'error';
}

onMounted(() => area.value?.focus());
</script>

<template>
  <div class="mbox" data-testid="message-box" @click.stop>
    <p v-if="state === 'sent'" class="sentok" role="status" data-testid="message-sent"><Icon name="check" size="18" /> {{ t('shell.message.sent') }}</p>
    <template v-else>
      <label class="sr-only" :for="`mbox-${userId}`">{{ t('shell.message.label', { name }) }}</label>
      <textarea
        :id="`mbox-${userId}`" ref="area" v-model="text" :maxlength="maxLength" :placeholder="t('shell.message.placeholder', { name })"
        data-testid="message-text" @keydown.stop
      />
      <div class="mrow">
        <label v-if="caseId" class="check"><input v-model="about" type="checkbox" data-testid="message-about"> {{ t('shell.message.about') }}</label>
        <span class="grow" />
        <button type="button" class="sbtn" data-testid="message-cancel" @click="emit('done', false)">{{ t('common.cancel') }}</button>
        <button type="button" class="sbtn pri" :disabled="!canSend" data-testid="message-send" @click="send">{{ t('shell.message.send') }}</button>
      </div>
      <p v-if="state === 'refused'" class="mnote bad" role="alert">{{ t('shell.message.refused') }}</p>
      <p v-else-if="state === 'tooMany'" class="mnote bad" role="alert">{{ t('shell.message.tooMany') }}</p>
      <p v-else-if="state === 'error'" class="mnote bad" role="alert">{{ t('common.error.generic') }}</p>
      <p class="mnote">{{ t('shell.message.arrives', { name }) }}</p>
      <p class="mnote" data-testid="message-hint">{{ t('shell.message.hint') }}</p>
    </template>
  </div>
</template>
