<script setup lang="ts">
import { computed, nextTick, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { localeNames, supportedLocales, type Locale } from '../i18n/locale';
import { allItems, type FhirQuestionnaire } from './fhir';
import { unknownPlaceholders, type TemplateText } from './responseToText';

// Mockup 16, Readable text in Template mode: one plain-text template per UI language with {linkId} placeholders, chips that insert
// them at the cursor (the form's groups; "Find a question" for the rest), and a warning for placeholders the current version does
// not have, for every language (it shows again after a new version is uploaded, since the form changes under the templates).
const props = defineProps<{ modelValue: TemplateText[]; questionnaire: FhirQuestionnaire | null; versionNumber: number }>();
const emit = defineEmits<{ 'update:modelValue': [value: TemplateText[]] }>();
const { t } = useI18n();
const area = ref<HTMLTextAreaElement | null>(null);
const find = ref('');
const shown = ref<Locale[]>(initialTabs());
const language = ref<Locale>(shown.value[0]!);

function initialTabs(): Locale[] {
  const present = supportedLocales.filter((l) => props.modelValue.some((x) => x.language === l));
  return present.length ? present : ['en'];
}

const missing = computed(() => supportedLocales.filter((l) => !shown.value.includes(l)));
const text = computed({
  get: () => props.modelValue.find((x) => x.language === language.value)?.text ?? '',
  set: (value: string) => {
    const others = props.modelValue.filter((x) => x.language !== language.value);
    const next = [...others, { language: language.value, text: value }];
    emit('update:modelValue', supportedLocales.flatMap((l) => next.filter((x) => x.language === l)));
  },
});
const items = computed(() => allItems(props.questionnaire));
const chips = computed(() => {
  const q = find.value.trim().toLowerCase();
  if (!q) return items.value.filter((i) => i.type === 'group');
  return items.value.filter((i) => `${i.linkId} ${i.text ?? ''}`.toLowerCase().includes(q)).slice(0, 8);
});
const unknown = computed(() => props.modelValue
  .map((x) => ({ language: x.language, ids: unknownPlaceholders(x.text, props.questionnaire) }))
  .filter((x) => x.ids.length > 0));
const warning = computed(() => unknown.value
  .map((x) => `${x.ids.map((id) => `{${id}}`).join(', ')} (${localeNames[x.language as Locale] ?? x.language})`)
  .join('; '));

const braced = (id: string) => `{${id}}`;

function addLanguage() {
  const next = missing.value[0];
  if (!next) return;
  shown.value = [...shown.value, next];
  language.value = next;
}

async function insert(linkId: string) {
  const el = area.value;
  const token = `{${linkId}}`;
  const start = el?.selectionStart ?? text.value.length;
  const end = el?.selectionEnd ?? start;
  text.value = text.value.slice(0, start) + token + text.value.slice(end);
  await nextTick();
  if (el) {
    el.focus();
    el.selectionStart = el.selectionEnd = start + token.length;
  }
}
</script>

<template>
  <div class="tpled" data-testid="template-editor">
    <div class="langs" role="tablist">
      <button
        v-for="l in shown" :key="l" type="button" role="tab" :aria-selected="language === l" :class="{ on: language === l }"
        :data-testid="`template-lang-${l}`" @click="language = l"
      >
        {{ localeNames[l] }}
      </button>
      <button v-if="missing.length" type="button" class="add" data-testid="template-add-language" @click="addLanguage">{{ t('questionnaire.text.addLanguage') }}</button>
    </div>
    <textarea
      ref="area" v-model="text" class="tpl" spellcheck="false" rows="6" :maxlength="4000" :aria-label="t('questionnaire.text.template')"
      data-testid="template-text"
    />
    <div class="ins">
      <span class="lbl2">{{ t('questionnaire.text.insert') }}</span>
      <button
        v-for="item in chips" :key="item.linkId" type="button" class="k" :class="{ grp: item.type === 'group' }"
        :title="item.type === 'group' ? `${item.text ?? ''} (${t('questionnaire.text.group')})` : item.text" data-testid="template-chip" @click="insert(item.linkId)"
      >
        {{ braced(item.linkId) }}
      </button>
      <input v-model="find" type="search" :placeholder="t('questionnaire.text.find')" :aria-label="t('questionnaire.text.find')" data-testid="template-find">
    </div>
    <p v-if="unknown.length" class="tplwarn" role="status" data-testid="template-warning">
      ⚠ {{ t('questionnaire.text.unknown', { version: versionNumber, ids: warning }) }}
    </p>
    <p class="hint">{{ t('questionnaire.text.hint', { code: '{id}' }) }}</p>
    <p class="hint" data-testid="template-markdown-hint">{{ t('questionnaire.text.markdownHint') }}</p>
    <button type="button" class="abtn sm planned ai" disabled :title="t('questionnaire.text.aiTitle')">{{ t('questionnaire.text.ai') }}</button>
  </div>
</template>

<style scoped>
.langs { display: flex; gap: 2px; margin-bottom: -1px; max-width: 680px; }
.langs button { padding: 5px 12px; font: inherit; font-size: 12.5px; color: var(--text-2); border: 1px solid transparent; border-bottom: 0; border-radius: 6px 6px 0 0; cursor: pointer; background: none; }
.langs button.on { background: var(--surface-2); border-color: var(--line); color: var(--text); font-weight: 600; }
.langs .add { color: var(--accent); }
.tpl { display: block; width: 100%; max-width: 680px; border: 1px solid var(--line); border-radius: 0 6px 6px 6px; padding: 9px 11px; background: var(--surface-2); color: var(--text); font: 13px/1.6 ui-monospace, Consolas, monospace; resize: vertical; box-sizing: border-box; }
.ins { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; margin: 8px 0 4px; max-width: 680px; }
.ins .lbl2 { color: var(--text-3); font-size: 12.5px; }
.ins .k { font: 12px ui-monospace, Consolas, monospace; background: var(--accent-soft); color: var(--accent); border-radius: 12px; padding: 2px 9px; cursor: pointer; border: 0; }
.ins .k.grp { background: var(--surface-2); border: 1px solid var(--line); color: var(--text-2); }
.ins input { border: 1px solid var(--line); border-radius: 12px; padding: 3px 10px; background: var(--surface); color: var(--text); font: inherit; font-size: 12.5px; width: 170px; }
.tplwarn { color: var(--admin); font-size: 12.5px; margin: 4px 0; max-width: 680px; }
.hint { color: var(--text-3); font-size: 12.5px; margin: 3px 0 0; max-width: 680px; }
.ai { margin-top: 8px; }
</style>
