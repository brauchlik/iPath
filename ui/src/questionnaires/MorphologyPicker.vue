<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { searchValueSet, type ValueSetCode } from '../api/valueSets';
import { ensureTitles, labelOf, morphologyPattern, rememberTitle } from '../content/valueSets';
import Icon from '../components/Icon.vue';

// K1c: the one picker for a morphology code. The value set is flat: type a code or a word and pick from the list (the server searches; nothing is
// kept per user). Only the code is stored. When the server holds no such value set (no folder configured), the box takes the code as typed and only
// the pattern is checked, here and on the server.
const props = withDefaults(defineProps<{ modelValue: string; valueSet: string | null | undefined; inputId: string; placeholder?: string }>(), { placeholder: undefined });
const emit = defineEmits<{ 'update:modelValue': [code: string] }>();
const { t, locale } = useI18n();

const query = ref('');
const results = ref<ValueSetCode[]>([]);
const open = ref(false);
const active = ref(-1);
const unavailable = ref(!props.valueSet);
let timer: ReturnType<typeof setTimeout> | undefined;
let latest = 0;

const listId = computed(() => `${props.inputId}-list`);
const label = computed(() => labelOf(props.valueSet, locale.value, props.modelValue));
const looksBad = computed(() => props.modelValue !== '' && !morphologyPattern.test(props.modelValue));

watch(() => props.valueSet, (id) => { unavailable.value = !id; });
watch(() => [props.modelValue, props.valueSet, locale.value] as const, () => {
  if (props.modelValue !== '') void ensureTitles(props.valueSet, locale.value, [props.modelValue]);
}, { immediate: true });
onBeforeUnmount(() => clearTimeout(timer));

async function search() {
  if (!props.valueSet) return;
  const mine = ++latest;
  const result = await searchValueSet(props.valueSet, locale.value, { q: query.value.trim(), take: 12 });
  if (mine !== latest) return;
  if (!result.ok) {
    if (result.status === 404 || result.status === 0) unavailable.value = true;
    results.value = [];
    return;
  }

  results.value = result.data.items;
  active.value = result.data.items.length > 0 ? 0 : -1;
  for (const item of result.data.items) rememberTitle(props.valueSet, locale.value, item.code, item.title);
}

function typed() {
  open.value = true;
  clearTimeout(timer);
  timer = setTimeout(() => void search(), 200);
}

function opened() {
  open.value = true;
  if (results.value.length === 0) void search();
}

function choose(item: ValueSetCode) {
  emit('update:modelValue', item.code);
  query.value = '';
  open.value = false;
}

function key(event: KeyboardEvent) {
  if (event.key === 'ArrowDown') {
    event.preventDefault();
    open.value = true;
    active.value = Math.min(results.value.length - 1, active.value + 1);
  } else if (event.key === 'ArrowUp') {
    event.preventDefault();
    active.value = Math.max(0, active.value - 1);
  } else if (event.key === 'Enter' && open.value && results.value[active.value]) {
    event.preventDefault();
    choose(results.value[active.value]!);
  } else if (event.key === 'Escape' && open.value) {
    event.stopPropagation();
    open.value = false;
  }
}

function closeSoon() {
  setTimeout(() => { open.value = false; }, 150);
}
</script>

<template>
  <div class="mpick" data-testid="morphology-picker">
    <div v-if="modelValue !== '' && !unavailable" class="mchosen" data-testid="morphology-chosen">
      <span>{{ label }}</span>
      <button type="button" class="mclear" :aria-label="t('shell.picker.clear', { code: modelValue })" data-testid="morphology-clear" @click="emit('update:modelValue', '')"><Icon name="close" size="18" /></button>
    </div>
    <template v-else-if="unavailable">
      <input
        :id="inputId" class="inp" :value="modelValue" :placeholder="placeholder ?? t('shell.morphology.pick')" :aria-invalid="looksBad ? 'true' : undefined"
        autocomplete="off" data-testid="morphology-plain" @input="emit('update:modelValue', ($event.target as HTMLInputElement).value.trim())"
      >
      <p v-if="looksBad" class="err" role="alert">{{ t('shell.picker.badMorphology') }}</p>
    </template>
    <div v-else class="mbox">
      <input
        :id="inputId" v-model="query" class="inp" type="search" role="combobox" autocomplete="off" aria-autocomplete="list" :aria-expanded="open"
        :aria-controls="listId" :aria-activedescendant="active >= 0 ? `${inputId}-opt-${active}` : undefined" :placeholder="placeholder ?? t('shell.morphology.pick')"
        data-testid="morphology-search" @input="typed" @focus="opened" @click="opened" @keydown="key" @blur="closeSoon"
      >
      <ul v-show="open" :id="listId" class="mlist" role="listbox" :aria-label="t('shell.morphology.label')">
        <li
          v-for="(item, i) in results" :id="`${inputId}-opt-${i}`" :key="item.code" role="option" :aria-selected="i === active" :class="{ on: i === active }"
          data-testid="morphology-option" @mousedown.prevent="choose(item)"
        >
          <code>{{ item.code }}</code> {{ item.title }}
        </li>
        <li v-if="results.length === 0" class="none" role="presentation">{{ t('shell.picker.noMatch') }}</li>
      </ul>
    </div>
  </div>
</template>

<style scoped>
.mpick { position: relative; min-width: 0; flex: 1; }
.mbox { position: relative; }
.mlist { position: absolute; z-index: 20; left: 0; right: 0; max-height: 260px; overflow: auto; margin: 2px 0 0; padding: 4px; list-style: none; background: var(--surface); border: 1px solid var(--line); border-radius: 6px; box-shadow: 0 6px 18px rgba(0, 0, 0, 0.12); }
.mlist li { padding: 6px 8px; border-radius: 4px; cursor: pointer; font-size: 13.5px; }
.mlist li.on, .mlist li:hover { background: var(--accent-soft); }
.mlist li.none { color: var(--text-2); cursor: default; }
.mlist code { color: var(--accent); margin-right: 4px; }
.mchosen { display: inline-flex; align-items: center; gap: 8px; background: var(--accent-soft); color: var(--accent); border-radius: 14px; padding: 3px 4px 3px 12px; font-size: 13.5px; }
.mclear { border: 0; background: none; color: inherit; cursor: pointer; font: inherit; padding: 2px 6px; border-radius: 10px; }
</style>
