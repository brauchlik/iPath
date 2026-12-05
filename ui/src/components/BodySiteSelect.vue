<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { searchValueSet, type ValueSetCode } from '../api/valueSets';
import Icon from './Icon.vue';
import { ensureTitles, rememberTitle, titleOf, wellFormed } from '../content/valueSets';

// WIZ4b: the body site as one field with autocomplete (the case edit page): type two letters of a name or a code, pick from the list. The same topography value set,
// titles and code pattern as the wizard's TopographyPicker (api/valueSets, content/valueSets); only the shape differs, a field instead of the tree. Only the code is
// stored. When the server holds no such value set the field takes a code as typed, checked against the pattern.
const props = defineProps<{ valueSet: string | null | undefined; errorKey?: string; readOnly?: boolean }>();
const site = defineModel<string | null>({ required: true });
const { t, locale } = useI18n();

const input = ref<HTMLInputElement | null>(null);
const query = ref('');
const results = ref<ValueSetCode[]>([]);
const open = ref(false);
const active = ref(-1);
const settledFor = ref('');
const unavailable = ref(!props.valueSet);
const badCode = ref(false);
let timer: ReturnType<typeof setTimeout> | undefined;
let latest = 0;

const label = computed(() => {
  if (!site.value) return '';
  const title = titleOf(props.valueSet, locale.value, site.value);
  return title ? `${title} (${site.value})` : site.value;
});
const searching = computed(() => query.value.trim().length >= 2 && query.value !== label.value);
const noMatch = computed(() => open.value && searching.value && settledFor.value === query.value.trim() && results.value.length === 0);

watch(() => [site.value, props.valueSet, locale.value] as const, () => {
  if (site.value) void ensureTitles(props.valueSet, locale.value, [site.value]);
}, { immediate: true });
watch(label, (text) => { if (!open.value) query.value = text; }, { immediate: true });
watch(() => props.valueSet, (set) => { unavailable.value = !set; });
onBeforeUnmount(() => clearTimeout(timer));

function typed() {
  clearTimeout(timer);
  badCode.value = false;
  if (unavailable.value) return;
  open.value = true;
  if (!searching.value) {
    results.value = [];
    return;
  }

  timer = setTimeout(async () => {
    const mine = ++latest;
    const asked = query.value.trim();
    const result = await searchValueSet(props.valueSet!, locale.value, { q: asked, take: 8 });
    if (mine !== latest) return;
    if (!result.ok && (result.status === 404 || result.status === 0)) unavailable.value = true;
    results.value = result.ok ? result.data.items : [];
    settledFor.value = result.ok ? asked : '';
    active.value = -1;
    if (result.ok) result.data.items.forEach((item) => rememberTitle(props.valueSet!, locale.value, item.code, item.title));
  }, 200);
}

function pick(item: ValueSetCode) {
  if (!item.pickable) return;
  site.value = item.code;
  close();
}

function close() {
  open.value = false;
  results.value = [];
  active.value = -1;
  query.value = label.value;
}

// Without a value set the typed text is the code.
function takeTyped() {
  if (!unavailable.value) return;
  const text = query.value.trim();
  if (text === '') {
    site.value = null;
    badCode.value = false;
    return;
  }

  const code = wellFormed('topography', text);
  badCode.value = code === null;
  if (code !== null) site.value = code;
}

function clear() {
  site.value = null;
  badCode.value = false;
  close();
  input.value?.focus();
}

function keys(event: KeyboardEvent) {
  if (event.key === 'ArrowDown' && results.value.length) {
    event.preventDefault();
    active.value = (active.value + 1) % results.value.length;
  } else if (event.key === 'ArrowUp' && results.value.length) {
    event.preventDefault();
    active.value = (active.value - 1 + results.value.length) % results.value.length;
  } else if (event.key === 'Enter') {
    event.preventDefault();
    const row = results.value[active.value] ?? (results.value.length === 1 ? results.value[0] : undefined);
    if (row) pick(row);
    else takeTyped();
  } else if (event.key === 'Escape' && open.value) {
    event.stopPropagation();
    close();
  }
}

// A pick with the mouse must not blur the field first (that would close the list before the click lands), hence mousedown.prevent on the rows.
defineExpose({ focus: () => input.value?.focus() });
</script>

<template>
  <div class="field bsel" data-testid="body-site-field">
    <label class="lbl" for="edit-site">{{ t('shell.case.bodySite') }}</label>
    <div class="bsel-row">
      <span class="bsel-box">
        <input
          id="edit-site" ref="input" v-model="query" class="inp" :placeholder="t('shell.caseEdit.bodySiteSearch')" autocomplete="off" data-testid="body-site-input"
          role="combobox" aria-autocomplete="list" :aria-expanded="open && results.length > 0" aria-controls="edit-site-list"
          :aria-activedescendant="open && active >= 0 && results[active] ? `edit-site-opt-${active}` : undefined"
          :aria-invalid="errorKey || badCode ? 'true' : undefined" :aria-describedby="errorKey ? 'edit-site-err' : undefined"
          @focus="($event.target as HTMLInputElement).select()" @input="typed" @keydown="keys" @blur="unavailable ? takeTyped() : close()"
        >
        <ul v-if="open && results.length" id="edit-site-list" class="bsel-list" role="listbox" data-testid="body-site-results">
          <li
            v-for="(item, i) in results" :id="`edit-site-opt-${i}`" :key="item.code" role="option" :aria-selected="i === active" :aria-disabled="!item.pickable" :class="{ on: i === active, off: !item.pickable }"
            @mousedown.prevent="pick(item)"
          >
            <span class="rn">{{ item.title }} <code>{{ item.code }}</code></span>
            <small v-if="item.path.length" class="path">{{ item.path.join(' › ') }}</small>
          </li>
        </ul>
        <small v-else-if="noMatch" class="muted" role="status" data-testid="body-site-nomatch">{{ t('shell.caseEdit.bodySiteNoMatch') }}</small>
        <button
          v-if="site && !readOnly" type="button" class="bsel-clear" data-testid="body-site-clear" :aria-label="t('shell.caseEdit.bodySiteClear')" :title="t('shell.caseEdit.bodySiteClear')"
          @click="clear"
        ><Icon name="close" size="18" /></button>
      </span>
    </div>
    <small v-if="errorKey" id="edit-site-err" class="err" role="alert" data-testid="body-site-error">{{ t(errorKey) }}</small>
    <small v-else-if="badCode" class="err" role="alert">{{ t('shell.wizard.forms.codeInvalid') }}</small>
  </div>
</template>
