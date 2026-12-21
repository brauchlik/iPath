<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { CaseResponseRow } from '../api/types';
import { formText, type FormText } from '../questionnaires/formText';
import { TemplateBlocks } from '../questionnaires/TemplateBlocks';
import Icon from './Icon.vue';

// The form text of the case page (mockup 09, "Description with a form"): the form's name in small caps, its readable text (the template of
// the reader's language, or the summary, or the answer list), and with a template or summary "Show form" / "Show all answers" folding out the grouped list. Empty answers never
// show. Drawn by iPath from the stored response as text ({{ }}, never v-html), no form library on the case page. A template with Markdown marks (TPLMD1) is drawn from its
// blocks (TemplateBlocks: strong, em, h3-h5, ul, p, br built as text nodes); a template without marks, the summary and the answer list stay plain text.
// The wizard's "How it will read" shows one live form (`live`, the answers typed so far) flat, with its own test ids, and never folds the list.
const props = defineProps<{ rows?: readonly CaseResponseRow[]; live?: { name: string; text: FormText } | null; flat?: boolean; testids?: { readable: string; answers: string } }>();
const { t, locale } = useI18n();

const forms = computed(() =>
  props.live
    ? [{ id: 'live', name: props.live.name, ...props.live.text }].filter((form) => form.count > 0)
    : (props.rows ?? [])
    .map((row) => ({
      id: row.questionnaireId,
      name: row.questionnaireName,
      ...formText(row, locale.value, { yes: t('questionnaire.text.yes'), no: t('questionnaire.text.no'), attachment: t('questionnaire.text.attachment') }),
    }))
    .filter((form) => form.count > 0),
);
</script>

<template>
  <div v-if="forms.length" class="formtext" :data-testid="flat ? undefined : 'form-text'">
    <section v-for="form in forms" :key="form.id" class="formblock">
      <p class="formsrc" :data-testid="flat ? undefined : 'form-source'">{{ t('shell.case.formSource', { name: form.name }) }}</p>
      <template v-if="form.mode !== 'AnswerList'">
        <div v-if="form.text && form.blocks" class="formtxt mdt" :data-testid="testids?.readable ?? 'form-readable'"><TemplateBlocks :blocks="form.blocks" /></div>
        <p v-else-if="form.text" class="formtxt" :data-testid="testids?.readable ?? 'form-readable'">{{ form.text }}</p>
        <details v-if="!flat" class="showform">
          <summary data-testid="show-form"><Icon class="fold" name="chevron_right" size="18" />{{ t(form.mode === 'Summary' ? 'shell.case.showAllAnswers' : 'shell.case.showForm', { n: form.count }) }}</summary>
          <dl class="alist" data-testid="form-answers">
            <template v-for="(group, g) in form.groups" :key="g">
              <div v-if="group.group" class="gh">{{ group.group }}</div>
              <template v-for="(row, r) in group.rows" :key="r"><dt>{{ row.question }}</dt><dd>{{ row.answer }}</dd></template>
            </template>
          </dl>
        </details>
      </template>
      <dl v-else class="alist" :data-testid="testids?.answers ?? 'form-answers'">
        <template v-for="(group, g) in form.groups" :key="g">
          <div v-if="group.group" class="gh">{{ group.group }}</div>
          <template v-for="(row, r) in group.rows" :key="r"><dt>{{ row.question }}</dt><dd>{{ row.answer }}</dd></template>
        </template>
      </dl>
    </section>
  </div>
</template>
