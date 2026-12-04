<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { cutLines, headerText } from '../content/caseHeader';
import Icon from './Icon.vue';

// WIZ4b: the header of the wizard's last page: the title (click-to-edit with a pencil button: a phone has no double click), under it the clinical
// information cut to five lines (the full text on demand) or, when that is empty, the questionnaire's Summary text. A title that is still empty is asked
// for here: the field is open from the start (`asked`), with a hint when it holds a suggestion. Nothing is saved here: the wizard saves the title with its next write.
const props = defineProps<{ clinical: string; summary: string; asked: boolean; suggested: boolean; errorKey: string }>();
const title = defineModel<string>('title', { required: true });
const emit = defineEmits<{ edited: []; confirm: [] }>();
const { t } = useI18n();

const editing = ref(props.asked);
const input = ref<HTMLInputElement | null>(null);
const body = ref<HTMLElement | null>(null);
const expanded = ref(false);
const overflowing = ref(false);

const shown = computed(() => headerText(props.clinical, props.summary));
const cut = computed(() => cutLines(shown.value.text));
const text = computed(() => (expanded.value ? shown.value.text : cut.value.text));
const more = computed(() => cut.value.cut || overflowing.value);

watch(() => props.asked, async (asked) => {
  if (asked) await edit();
});
// A wrapped line the style cuts is no line break of the text: measure what the box shows.
async function measure() {
  await nextTick();
  const el = body.value;
  overflowing.value = !expanded.value && el !== null && el.scrollHeight > el.clientHeight + 1;
}

watch([text, expanded], () => void measure());
onMounted(() => void measure());

async function edit() {
  editing.value = true;
  await nextTick();
  input.value?.focus();
}

// Done: confirms the title (a suggestion becomes the user's own) and leaves the field, but never with an empty title (it is asked for, not optional).
function done() {
  if (title.value.trim()) {
    editing.value = false;
    emit('confirm');
  } else {
    input.value?.focus();
  }
}

defineExpose({ focusTitle: edit });
</script>

<template>
  <div class="wz-head" data-testid="wizard-header">
    <div v-if="editing" class="wh-edit">
      <label class="lbl" for="wz-header-title">{{ t('shell.wizard.title') }}</label>
      <div class="wh-row">
        <input
          id="wz-header-title" ref="input" v-model="title" class="inp" maxlength="200" data-testid="header-title-input" :placeholder="t('shell.wizard.titlePlaceholder')"
          :aria-invalid="errorKey ? 'true' : undefined" :aria-describedby="errorKey ? 'wz-header-title-err' : suggested ? 'wz-header-title-hint' : undefined"
          @input="emit('edited')" @keydown.enter.prevent="done"
        >
        <button type="button" class="use" :title="t('shell.wizard.headerTitleDone')" :aria-label="t('shell.wizard.headerTitleDone')" data-testid="header-title-done" @click="done"><Icon name="check" size="20" /></button>
      </div>
      <small v-if="errorKey" id="wz-header-title-err" class="err" data-testid="header-title-error">{{ t(errorKey) }}</small>
      <small v-else-if="suggested" id="wz-header-title-hint" class="hintline" data-testid="header-title-hint">{{ t('shell.wizard.headerTitleCheck') }}</small>
    </div>
    <div v-else class="wh-title">
      <h2 class="wh-t" data-testid="header-title">{{ title }}</h2>
      <button type="button" class="wh-pencil" :title="t('shell.wizard.headerTitleEdit')" :aria-label="t('shell.wizard.headerTitleEdit')" data-testid="header-title-edit" @click="edit"><Icon name="edit" size="18" /></button>
    </div>
    <template v-if="shown.kind !== 'none'">
      <p ref="body" class="wh-body" :class="{ clamp: !expanded }" :data-kind="shown.kind" data-testid="header-text">{{ text }}</p>
      <button v-if="more || expanded" type="button" class="link wh-more" :aria-expanded="expanded" data-testid="header-more" @click="expanded = !expanded">
        {{ t(expanded ? 'shell.wizard.headerShowLess' : 'shell.wizard.headerShowAll') }}
      </button>
    </template>
  </div>
</template>
