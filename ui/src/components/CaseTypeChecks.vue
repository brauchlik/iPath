<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { caseTypeChoices, isTicked, toggleCaseType } from '../notifications/caseTypeFilter';

// NOTIF2: the case types as a list of check boxes (the case-type filter of the notification settings). None ticked means every case type.
const props = defineProps<{ modelValue: string[]; groupTypes?: string[]; readonly?: boolean; testid: string }>();
const emit = defineEmits<{ 'update:modelValue': [value: string[]] }>();
const { t } = useI18n();
const choices = computed(() => caseTypeChoices(props.modelValue, props.groupTypes ?? []));
</script>

<template>
  <div class="casetypes" :data-testid="testid">
    <label v-for="choice in choices" :key="choice.code" class="check">
      <input type="checkbox" :checked="isTicked(modelValue, choice.code)" :disabled="readonly" @change="emit('update:modelValue', toggleCaseType(modelValue, choice.code))">
      {{ choice.key ? t(choice.key) : choice.code }}
    </label>
  </div>
</template>

<style scoped>
.casetypes { display: flex; flex-wrap: wrap; gap: 4px 16px; margin: 2px 0 6px; }
.check { display: flex; align-items: center; gap: 6px; font-size: 14px; color: var(--text); }
</style>
