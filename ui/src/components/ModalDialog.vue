<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import Icon from './Icon.vue';

// A modal dialog on the native <dialog>: the page behind is inert, Esc and the close button close it, and it is shown as soon as it is
// rendered (the parent renders it with v-if). The focus returns to the control that opened it.
// persistent: no close button, Esc and the backdrop do nothing; only the footer's own button closes it (a secret shown once).
const props = defineProps<{ title: string; subtitle?: string; wide?: boolean; persistent?: boolean }>();
const emit = defineEmits<{ close: [] }>();
const { t } = useI18n();
const dialog = ref<HTMLDialogElement | null>(null);
let opener: HTMLElement | null = null;

onMounted(() => {
  opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  dialog.value?.showModal();
});

function onClose() {
  emit('close');
  if (opener?.isConnected) opener.focus();
}

function onBackdrop(event: MouseEvent) {
  if (!props.persistent && event.target === dialog.value) dialog.value?.close();
}

function onCancel(event: Event) {
  if (props.persistent) event.preventDefault();
}
</script>

<template>
  <dialog ref="dialog" class="mdialog" :class="{ wide }" aria-labelledby="mdialog-title" @close="onClose" @cancel="onCancel" @click="onBackdrop">
    <header class="md-head">
      <h2 id="mdialog-title">{{ title }}</h2>
      <span v-if="subtitle" class="md-sub">{{ subtitle }}</span>
      <button v-if="!persistent" type="button" class="md-x" :aria-label="t('common.close')" @click="dialog?.close()"><Icon name="close" size="20" /></button>
    </header>
    <div class="md-body"><slot /></div>
    <footer v-if="$slots.footer" class="md-foot"><slot name="footer" :close="() => dialog?.close()" /></footer>
  </dialog>
</template>
