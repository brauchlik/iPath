<script setup lang="ts">
import { ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { defaultValueSet, ensureTitles, labelOf } from '../content/valueSets';
import TopographyPicker from './TopographyPicker.vue';
import Icon from '../components/Icon.vue';

// R42: the body sites of a questionnaire as chips with ×, added with the tree picker of the case wizard (search by words, the tree shows the finer
// codes). The stored value is the array of codes, as before; the names come from the system's default topography value set.
const props = defineProps<{ modelValue: string[]; inputId: string }>();
const emit = defineEmits<{ 'update:modelValue': [value: string[]] }>();
const { t, locale } = useI18n();
const open = ref(false);
const set = defaultValueSet.topography;

watch(() => [props.modelValue, locale.value] as const, () => void ensureTitles(set, locale.value, props.modelValue), { immediate: true, deep: true });

function toggle(code: string) {
  emit('update:modelValue', props.modelValue.includes(code) ? props.modelValue.filter((c) => c !== code) : [...props.modelValue, code]);
}

function remove(code: string) {
  emit('update:modelValue', props.modelValue.filter((c) => c !== code));
}
</script>

<template>
  <div data-testid="body-sites">
    <div class="chipsel">
      <span v-for="code in modelValue" :key="code" class="c" data-testid="body-site-chip">{{ labelOf(set, locale, code) }}<button type="button" :aria-label="t('questionnaire.bodySites.remove', { site: code })" @click="remove(code)"><Icon name="close" size="16" /></button></span>
      <button :id="inputId" type="button" class="add" :aria-expanded="open" data-testid="body-sites-open" @click="open = !open">{{ open ? t('questionnaire.bodySites.done') : t('questionnaire.bodySites.add') }}</button>
    </div>
    <div v-if="open" class="pickbox">
      <TopographyPicker multiple :site="null" summary="" :value-set="set" :selected="modelValue" @pick="toggle" />
    </div>
  </div>
</template>

<style scoped>
.chipsel { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; border: 1px solid var(--line); border-radius: 6px; padding: 6px 8px; background: var(--surface-2); max-width: 620px; }
.chipsel .c { background: var(--accent-soft); color: var(--accent); border-radius: 12px; padding: 2px 9px; font-size: 12.5px; }
.chipsel .c button { border: 0; background: none; color: inherit; margin-left: 5px; cursor: pointer; font: inherit; padding: 0; }
.chipsel .add { border: 0; background: none; color: var(--accent); cursor: pointer; font: inherit; padding: 0; }
.pickbox { margin-top: 8px; max-width: 760px; }
</style>
