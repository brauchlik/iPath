<script setup lang="ts">
import { computed } from 'vue';
import type { SettingDescriptor } from '../content/settings';

// REVIEW3 (R13, R14): one setting as one row: the label with its short help text under it on the left, the control on the right. A row whose
// control is a long list of buttons (more than four) puts the buttons under the label instead, so no label wraps. The owner keeps the draft.
const props = defineProps<{ setting: SettingDescriptor; modelValue: string }>();
const emit = defineEmits<{ 'update:modelValue': [value: string] }>();
const id = computed(() => `set-${props.setting.key}`);
const selected = computed(() => props.setting.options?.find((o) => o.value === props.modelValue));
const stacked = computed(() => props.setting.control === 'options' && (props.setting.options?.length ?? 0) > 4);
const input = (event: Event) => emit('update:modelValue', (event.target as HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement).value);
</script>

<template>
  <div class="fld srow" :class="{ stack: stacked }" :data-setting="setting.key">
    <div class="slab">
      <span v-if="setting.control === 'options'" :id="`${id}-label`" class="flabel">{{ setting.label }}</span>
      <label v-else :for="id">{{ setting.label }}</label>
      <p :id="`${id}-hint`" class="hint">{{ setting.explanation }}</p>
    </div>
    <div class="sctl">
      <div v-if="setting.control === 'options'" class="seg" role="group" :aria-labelledby="`${id}-label`">
        <button
          v-for="option in setting.options" :key="option.value" type="button" :class="{ on: modelValue === option.value }"
          :aria-pressed="modelValue === option.value" :disabled="!setting.editable" :data-value="option.value" @click="emit('update:modelValue', option.value)"
        >
          {{ option.label }}
        </button>
      </div>
      <select v-else-if="setting.control === 'select'" :id="id" :value="modelValue" class="inp" :disabled="!setting.editable" :aria-describedby="`${id}-hint`" @change="input">
        <option v-for="option in setting.options" :key="option.value" :value="option.value">{{ option.label }}</option>
      </select>
      <textarea
        v-else-if="setting.control === 'shortText'" :id="id" :value="modelValue" class="inp" rows="2" :maxlength="setting.maxLength"
        :readonly="!setting.editable" :aria-describedby="`${id}-hint`" @input="input"
      />
      <textarea
        v-else-if="setting.control === 'longText'" :id="id" :value="modelValue" class="inp" rows="6" :maxlength="setting.maxLength"
        :readonly="!setting.editable" :aria-describedby="`${id}-hint`" @input="input"
      />
      <input
        v-else :id="id" :value="modelValue" class="inp" :maxlength="setting.maxLength" :readonly="!setting.editable"
        :aria-invalid="setting.message ? 'true' : undefined" :aria-describedby="`${id}-hint`" @input="input"
      >
      <p v-if="setting.control === 'options' && selected?.explanation" class="hint" data-testid="option-explanation">{{ selected.explanation }}</p>
    </div>
    <p v-if="setting.message" class="err" role="alert" data-testid="setting-message">{{ setting.message }}</p>
  </div>
</template>
