<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';

// CFIELD1: showSubtitle false (the group hides it): no subtitle field; the stored subtitle stays in the model and is sent back unchanged.
withDefaults(defineProps<{ titleErrorKey: string; subtitleErrorKey?: string; showSubtitle?: boolean }>(), { subtitleErrorKey: undefined, showSubtitle: true });
const title = defineModel<string>('title', { required: true });
const subtitle = defineModel<string>('subtitle', { default: '' });
const accessionNo = defineModel<string>('accessionNo', { required: true });
const { t } = useI18n();
const titleInput = ref<HTMLInputElement | null>(null);
const subtitleInput = ref<HTMLInputElement | null>(null);

defineExpose({ focusTitle: () => titleInput.value?.focus(), focusSubtitle: () => subtitleInput.value?.focus() });
</script>

<template>
  <!-- R30: the grid places accession no. and title (1:3), then body site (the slot) and subtitle (1:3); on a phone they stack, see main.css (.edithead) -->
  <div class="edithead">
    <div class="field eh-acc">
      <label class="lbl" for="edit-accno">{{ t('shell.wizard.accessionNo') }}</label>
      <input id="edit-accno" v-model="accessionNo" class="inp" maxlength="50">
    </div>
    <div class="field eh-title">
      <label class="lbl" for="edit-title">{{ t('shell.wizard.title') }}</label>
      <input id="edit-title" ref="titleInput" v-model="title" class="inp" maxlength="200"
             :aria-invalid="titleErrorKey ? 'true' : undefined" :aria-describedby="titleErrorKey ? 'edit-title-err' : undefined"
      >
      <small v-if="titleErrorKey" id="edit-title-err" class="err">{{ t(titleErrorKey) }}</small>
    </div>
    <div class="eh-site"><slot /></div>
    <div v-if="showSubtitle" class="field eh-sub">
      <label class="lbl" for="edit-subtitle">{{ t('shell.wizard.subtitle') }}</label>
      <input id="edit-subtitle" ref="subtitleInput" v-model="subtitle" class="inp" maxlength="300" data-testid="edit-subtitle"
             :aria-invalid="subtitleErrorKey ? 'true' : undefined" :aria-describedby="subtitleErrorKey ? 'edit-subtitle-err' : undefined"
      >
      <small v-if="subtitleErrorKey" id="edit-subtitle-err" class="err">{{ t(subtitleErrorKey) }}</small>
    </div>
  </div>
</template>
