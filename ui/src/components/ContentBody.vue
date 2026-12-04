<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import type { PublicPage } from '../api/news';
import MarkdownView from './MarkdownView.vue';

// The inside of a content page: its title and Markdown text, or why there is none.
defineProps<{ status: 'loading' | 'ready' | 'missing' | 'error'; page: PublicPage | null }>();
const { t } = useI18n();
</script>

<template>
  <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
  <template v-else-if="status === 'ready' && page">
    <h1 tabindex="-1" data-testid="content-title">{{ page.title }}</h1>
    <MarkdownView :source="page.body" :heading-offset="1" data-testid="content-body" />
  </template>
  <template v-else>
    <h1 tabindex="-1">{{ status === 'missing' ? t('common.notFound.title') : t('common.error.generic') }}</h1>
    <p v-if="status === 'missing'" class="sub">{{ t('common.notFound.text') }}</p>
  </template>
</template>
