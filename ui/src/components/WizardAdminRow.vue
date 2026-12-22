<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';

defineProps<{ titleErrorKey: string; showSubtitle?: boolean; subtitleErrorKey?: string; titleHint?: string }>();
const accessionNo = defineModel<string>('accessionNo', { required: true });
const title = defineModel<string>('title', { required: true });
const subtitle = defineModel<string>('subtitle', { default: '' });
const { t } = useI18n();
const titleInput = ref<HTMLInputElement | null>(null);

const subtitleInput = ref<HTMLInputElement | null>(null);

defineExpose({ focusTitle: () => titleInput.value?.focus(), focusSubtitle: () => subtitleInput.value?.focus() });
</script>

<template>
  <div class="adminrow">
    <div class="field acc">
      <label class="lbl" for="wz-accno">{{ t('shell.wizard.accessionNo') }} <em class="hint">{{ t('shell.wizard.optional') }}</em></label>
      <input id="wz-accno" v-model="accessionNo" class="inp" maxlength="50" :placeholder="t('shell.wizard.accessionNoPlaceholder')">
    </div>
    <div class="field ttl">
      <label class="lbl" for="wz-title">{{ t('shell.wizard.title') }}</label>
      <input id="wz-title" ref="titleInput" v-model="title" class="inp" maxlength="200" :placeholder="t('shell.wizard.titlePlaceholder')"
             :aria-invalid="titleErrorKey ? 'true' : undefined" :aria-describedby="titleErrorKey ? 'wz-title-err' : undefined"
      >
      <small v-if="titleErrorKey" id="wz-title-err" class="err">{{ t(titleErrorKey) }}</small>
      <small v-else-if="titleHint" class="hintline" data-testid="title-auto-hint">{{ titleHint }}</small>
    </div>
  </div>
  <div v-if="showSubtitle" class="field sbt">
    <label class="lbl" for="wz-subtitle">{{ t('shell.wizard.subtitle') }} <em class="hint">{{ t('shell.wizard.optional') }}</em></label>
    <input id="wz-subtitle" ref="subtitleInput" v-model="subtitle" class="inp" maxlength="300" :placeholder="t('shell.wizard.subtitlePlaceholder')" data-testid="wizard-subtitle"
           :aria-invalid="subtitleErrorKey ? 'true' : undefined" :aria-describedby="subtitleErrorKey ? 'wz-subtitle-err' : undefined"
    >
    <small v-if="subtitleErrorKey" id="wz-subtitle-err" class="err">{{ t(subtitleErrorKey) }}</small>
  </div>
  <p class="sub adminsub">{{ t('shell.wizard.adminHint') }}</p>
</template>
