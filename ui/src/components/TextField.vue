<script setup lang="ts">
defineProps<{
  id: string;
  label: string;
  type?: string;
  autocomplete?: string;
  inputmode?: 'email' | 'text';
  maxlength?: number;
  hint?: string;
  error?: string;
  readonly?: boolean;
}>();
const model = defineModel<string>({ required: true });
</script>

<template>
  <div class="field">
    <div class="lbl">
      <label :for="id">{{ label }}</label>
      <span v-if="hint" :id="`${id}-hint`" class="hint">{{ hint }}</span>
    </div>
    <input
      :id="id"
      v-model="model"
      class="inp"
      :type="type ?? 'text'"
      :autocomplete="autocomplete"
      :inputmode="inputmode"
      :maxlength="maxlength"
      :readonly="readonly"
      :aria-invalid="error ? 'true' : undefined"
      :aria-describedby="[hint ? `${id}-hint` : '', error ? `${id}-error` : ''].filter(Boolean).join(' ') || undefined"
    >
    <p v-if="error" :id="`${id}-error`" class="err">{{ error }}</p>
  </div>
</template>
