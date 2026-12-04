<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';

defineProps<{ titleErrorKey: string; subtitleErrorKey?: string }>();
const title = defineModel<string>('title', { required: true });
const subtitle = defineModel<string>('subtitle', { default: '' });
const accessionNo = defineModel<string>('accessionNo', { required: true });
const { t } = useI18n();
const titleInput = ref<HTMLInputElement | null>(null);
const subtitleInput = ref<HTMLInputElement | null>(null);

defineExpose({ focusTitle: () => titleInput.value?.focus(), focusSubtitle: () => subtitleInput.value?.focus() });
</script>

<template>
  <div class="field">
    <label class="lbl" for="edit-title">{{ t('shell.wizard.title') }}</label>
    <input id="edit-title" ref="titleInput" v-model="title" class="inp" maxlength="200"
           :aria-invalid="titleErrorKey ? 'true' : undefined" :aria-describedby="titleErrorKey ? 'edit-title-err' : undefined"
    >
    <small v-if="titleErrorKey" id="edit-title-err" class="err">{{ t(titleErrorKey) }}</small>
  </div>
  <div class="adminrow editrow">
    <div class="field acc">
      <label class="lbl" for="edit-accno">{{ t('shell.wizard.accessionNo') }}</label>
      <input id="edit-accno" v-model="accessionNo" class="inp" maxlength="50">
    </div>
    <div class="field ttl">
      <label class="lbl" for="edit-subtitle">{{ t('shell.wizard.subtitle') }}</label>
      <input id="edit-subtitle" ref="subtitleInput" v-model="subtitle" class="inp" maxlength="300" data-testid="edit-subtitle"
             :aria-invalid="subtitleErrorKey ? 'true' : undefined" :aria-describedby="subtitleErrorKey ? 'edit-subtitle-err' : undefined"
      >
      <small v-if="subtitleErrorKey" id="edit-subtitle-err" class="err">{{ t(subtitleErrorKey) }}</small>
    </div>
  </div>
</template>
