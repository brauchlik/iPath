<script setup lang="ts">
// Mockup 16: one switch, green "Active" or grey "Inactive", instead of a status badge.
defineProps<{ modelValue: boolean; onLabel: string; offLabel: string; title?: string; disabled?: boolean; testid?: string }>();
const emit = defineEmits<{ 'update:modelValue': [value: boolean] }>();
</script>

<template>
  <label class="asw" :class="{ on: modelValue }" :title="title" :data-testid="testid ?? 'active-switch'">
    <input
      type="checkbox" role="switch" :checked="modelValue" :disabled="disabled" :aria-checked="modelValue"
      @change="emit('update:modelValue', ($event.target as HTMLInputElement).checked)"
    >
    <span class="track"><span class="knob" /></span>
    <span>{{ modelValue ? onLabel : offLabel }}</span>
  </label>
</template>
