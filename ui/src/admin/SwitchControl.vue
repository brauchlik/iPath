<script setup lang="ts">
// Mockup 18: the plain on/off switch at the right of a settings row (read-only mode, a language). Locked: always on, cannot be changed.
// UIMOB1: with `onText` and `offText` the state is also written next to the switch in plain text ("On" / "Paused", "Yes" / "No"), so it does not depend on the knob.
const props = defineProps<{ modelValue: boolean; label: string; locked?: boolean; disabled?: boolean; testid?: string; onText?: string; offText?: string; id?: string }>();
const emit = defineEmits<{ 'update:modelValue': [value: boolean] }>();
// UIMOB1: the state text beside the switch is part of the target. preventDefault: inside a <label> the click must not toggle a second time through the label.
const textClick = () => {
  if (!props.locked && !props.disabled) emit('update:modelValue', !props.modelValue);
};
</script>

<template>
  <span class="swc">
    <button
      :id="id" type="button" role="switch" class="sw" :class="{ on: modelValue, lock: locked }" :aria-checked="modelValue" :aria-label="label"
      :disabled="locked || disabled" :data-testid="testid" @click="emit('update:modelValue', !modelValue)"
    />
    <span v-if="props.onText !== undefined || props.offText !== undefined" class="swt" :data-testid="testid ? `${testid}-state` : undefined" @click.prevent="textClick">{{ modelValue ? props.onText : props.offText }}</span>
  </span>
</template>

<style scoped>
.swc { display: inline-flex; align-items: center; gap: 8px; }
.swt { position: relative; font-size: 13px; color: var(--text-2); white-space: nowrap; cursor: pointer; }
/* UIMOB1: on a touch screen the switch and its text are a 44 px high target (an invisible area; the look stays). */
@media (pointer: coarse) {
  .sw::before, .swt::before { content: ""; position: absolute; inset: -12px -6px; }
  .swt::before { inset: -14px -4px; }
}
.sw { position: relative; width: 36px; height: 20px; border-radius: 10px; background: var(--line); cursor: pointer; flex: none; transition: background .15s; border: 0; padding: 0; }
.sw::after { content: ""; position: absolute; top: 2px; left: 2px; width: 16px; height: 16px; border-radius: 50%; background: #fff; box-shadow: 0 1px 2px rgba(0, 0, 0, .3); transition: left .15s; }
.sw.on { background: var(--accent); }
.sw.on::after { left: 18px; }
.sw.lock { opacity: .55; cursor: default; }
.sw:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
</style>
