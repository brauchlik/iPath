<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import CaseFormText from './CaseFormText.vue';
import type { FormText } from '../questionnaires/formText';
import WizardDiscardDialog from './WizardDiscardDialog.vue';
import WizardHeader from './WizardHeader.vue';
import Icon from './Icon.vue';

// The frame of the case wizard: header, step list (done steps with a check, the label folds away on a phone), the card area with the failure line
// and the focus heading, the status slot (the AI line, AI1b), the footer slot and the discard dialog.
defineProps<{ groupName: string; saved: boolean; labels: string[]; step: number; headline: string; failureKey: string; hintKey?: string; conflict?: boolean; discardWhat: string; readAs?: { live: { name: string; text: FormText } | null; description: string } | null }>();
defineEmits<{ close: []; discard: []; reload: [] }>();
const { t } = useI18n();
const heading = ref<HTMLElement | null>(null);
const dialog = ref<InstanceType<typeof WizardDiscardDialog> | null>(null);

defineExpose({ focus: () => heading.value?.focus(), closeConfirm: () => dialog.value?.close() });
</script>

<template>
  <WizardHeader :group-name="groupName" :saved="saved" @close="$emit('close')" @discard="dialog?.show()" />
  <nav class="wz-steps" :aria-label="t('shell.wizard.steps')">
    <ol>
      <li v-for="(label, i) in labels" :key="i" :aria-current="step === i ? 'step' : undefined" :class="{ on: step === i, done: step > i }">
        <span class="n"><Icon v-if="step > i" name="check" size="14" /><template v-else>{{ i + 1 }}</template></span> <span class="lbltxt">{{ label }}</span>
      </li>
    </ol>
  </nav>

  <main class="wz-body">
    <div class="wz-wrap">
      <h1 ref="heading" tabindex="-1" class="sr-only">{{ headline }} · {{ t('shell.wizard.newCase') }}</h1>
      <div v-if="failureKey" class="note bad" role="alert">
        {{ t(failureKey) }}
        <button v-if="conflict" type="button" class="sbtn" data-testid="wizard-reload" @click="$emit('reload')">{{ t('shell.wizard.reloadCase') }}</button>
      </div>
      <div v-if="hintKey" class="note" role="status" data-testid="wizard-close-hint">{{ t(hintKey) }}</div>
      <slot name="status" />
      <slot />
      <template v-if="readAs">
        <details class="wz-card readas" data-testid="wizard-read-as">
          <summary><Icon class="fold" name="chevron_right" size="18" /><b>{{ t('shell.wizard.readAs') }}</b> <span class="muted">· {{ t('shell.wizard.readAsHint') }}</span></summary>
          <div class="readtxt">
            <CaseFormText :live="readAs.live" flat :testids="{ readable: 'read-as-form', answers: 'read-as-form' }" />
            <template v-if="readAs.description.trim()">
              <p v-if="readAs.live && readAs.live.text.count > 0" class="freelbl">{{ t('shell.case.senderComment') }}</p>
              <p class="formtxt" data-testid="read-as-text">{{ readAs.description.trim() }}</p>
            </template>
            <p v-if="!(readAs.live && readAs.live.text.count > 0) && !readAs.description.trim()" class="muted">{{ t('shell.wizard.readAsEmpty') }}</p>
          </div>
        </details>
        <p class="wz-who" data-testid="who">{{ t('shell.wizard.who', { group: groupName }) }}</p>
      </template>
    </div>
  </main>

  <footer class="wz-foot">
    <slot name="footer" />
  </footer>

  <WizardDiscardDialog ref="dialog" :what="discardWhat" @discard="$emit('discard')" />
</template>
