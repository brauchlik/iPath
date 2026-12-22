<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import type { BodySiteQualifier, BodySiteQualifierAxis } from '../api/types';

// BSQ1: one optional select per qualifier axis of the chosen body site. No axes -> nothing.
const props = defineProps<{ axes: readonly BodySiteQualifierAxis[]; modelValue: readonly BodySiteQualifier[] }>();
const emit = defineEmits<{ 'update:modelValue': [value: BodySiteQualifier[]] }>();
const { t } = useI18n();

function selected(axis: BodySiteQualifierAxis): BodySiteQualifier | undefined {
  return props.modelValue.find((q) => q.axis === axis.axis);
}

function displayOptions(axis: BodySiteQualifierAxis) {
  const q = selected(axis);
  if (!q || axis.options.some((o) => o.code === q.code && o.system === q.system)) return axis.options;
  return [...axis.options, { code: q.code, system: q.system, display: q.code }];
}

function choose(axis: BodySiteQualifierAxis, code: string) {
  const option = axis.options.find((o) => o.code === code);
  const rest = new Map(props.modelValue.filter((q) => q.axis !== axis.axis).map((q) => [q.axis, q]));
  if (option) rest.set(axis.axis, { axis: axis.axis, code: option.code, system: option.system });
  emit('update:modelValue', props.axes.flatMap((a) => { const q = rest.get(a.axis); return q ? [q] : []; }));
}
</script>

<template>
  <div v-if="axes.length" class="bsq" data-testid="body-site-qualifiers">
    <div v-for="axis in axes" :key="axis.axis" class="field bsq-field">
      <label class="lbl" :for="`bsq-${axis.axis}`">{{ axis.title }}</label>
      <select :id="`bsq-${axis.axis}`" class="inp" :value="selected(axis)?.code ?? ''" :data-testid="`body-site-qualifier-${axis.axis}`" @change="choose(axis, ($event.target as HTMLSelectElement).value)">
        <option value="">{{ t('shell.wizard.qualifierNone') }}</option>
        <option v-for="option in displayOptions(axis)" :key="`${option.system}:${option.code}`" :value="option.code">{{ option.display }}</option>
      </select>
    </div>
  </div>
</template>

<style scoped>
.bsq { display: flex; flex-wrap: wrap; gap: 10px 14px; margin-top: 10px; }
.bsq-field { flex: 1 1 150px; min-width: 0; }
</style>
