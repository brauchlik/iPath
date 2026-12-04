<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import MarkdownView from '../components/MarkdownView.vue';

// The editing part every content text shares (front page, pages, terms): optional title, Markdown text and a live preview beside it
// (mockup 20). `title`: null for a text without one (the terms). The preview is the one renderer, the same as readers get.
const props = defineProps<{ title: string | null; body: string; titleLabel?: string; textLabel: string; testid: string; maxBody: number; headingOffset?: number }>();
const emit = defineEmits<{ 'update:title': [value: string]; 'update:body': [value: string] }>();
const { t } = useI18n();
const onTitle = (event: Event) => emit('update:title', (event.target as HTMLInputElement).value);
const onBody = (event: Event) => emit('update:body', (event.target as HTMLTextAreaElement).value);
</script>

<template>
  <div class="ctled">
    <div class="ed">
      <div>
        <template v-if="props.title !== null">
          <label class="lb" :for="`${testid}-title`">{{ titleLabel }}</label>
          <input :id="`${testid}-title`" :value="props.title" maxlength="200" :data-testid="`${testid}-title`" @input="onTitle">
        </template>
        <label class="lb" :for="`${testid}-text`">{{ textLabel }}</label>
        <textarea :id="`${testid}-text`" :value="props.body" :maxlength="maxBody" :data-testid="`${testid}-text`" @input="onBody" />
        <p class="hint">{{ t('content.markdownHint') }}</p>
      </div>
      <div class="pv">
        <p class="pvtag">{{ t('content.preview') }}</p>
        <h3 v-if="props.title !== null" :data-testid="`${testid}-preview-title`">{{ props.title }}</h3>
        <MarkdownView :source="props.body" :heading-offset="headingOffset ?? 2" :data-testid="`${testid}-preview`" />
      </div>
    </div>
  </div>
</template>
