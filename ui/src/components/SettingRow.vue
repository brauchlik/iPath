<script setup lang="ts">
import { computed } from 'vue';
import type { SettingDescriptor } from '../content/settings';
import SwitchControl from '../admin/SwitchControl.vue';
import { switchOptions } from '../content/settingSwitch';

// REVIEW3 (R13, R14): one setting as one row: the label with its short help text under it on the left, the control on the right. A row whose
// control is a long list of buttons (more than four) puts the buttons under the label instead, so no label wraps. The owner keeps the draft.
// UIMOB1: a choice of exactly "on" and "off" is a real switch (SwitchControl, the state written next to it), not a two-button segment; segments are for three or more options.
const props = defineProps<{ setting: SettingDescriptor; modelValue: string }>();
const emit = defineEmits<{ 'update:modelValue': [value: string] }>();
const id = computed(() => `set-${props.setting.key}`);
const selected = computed(() => props.setting.options?.find((o) => o.value === props.modelValue));
const onOff = computed(() => (props.setting.control === 'options' ? switchOptions(props.setting.options, props.modelValue) : null));
const stacked = computed(() => props.setting.control === 'options' && (props.setting.options?.length ?? 0) > 4);
const input = (event: Event) => emit('update:modelValue', (event.target as HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement).value);
</script>

<template>
  <div class="fld srow" :class="{ stack: stacked, swrow: onOff !== null }" :data-setting="setting.key">
    <div class="slab">
      <label v-if="onOff" :id="`${id}-label`" :for="id" class="flabel">{{ setting.label }}</label>
      <span v-else-if="setting.control === 'options'" :id="`${id}-label`" class="flabel">{{ setting.label }}</span>
      <label v-else :for="id">{{ setting.label }}</label>
      <p :id="`${id}-hint`" class="hint">{{ setting.explanation }}</p>
      <p v-if="onOff && selected?.explanation" class="hint" data-testid="option-explanation">{{ selected.explanation }}</p>
    </div>
    <div class="sctl">
      <SwitchControl
        v-if="onOff" :id="id" :model-value="modelValue === 'on'" :label="setting.label" :disabled="!setting.editable" :on-text="onOff.on.label" :off-text="onOff.off.label"
        :testid="`${id}-switch`" @update:model-value="emit('update:modelValue', $event ? 'on' : 'off')"
      />
      <div v-else-if="setting.control === 'options'" class="seg" role="group" :aria-labelledby="`${id}-label`">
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
      <p v-if="setting.control === 'options' && !onOff && selected?.explanation" class="hint" data-testid="option-explanation">{{ selected.explanation }}</p>
    </div>
    <p v-if="setting.message" class="err" role="alert" data-testid="setting-message">{{ setting.message }}</p>
  </div>
</template>
